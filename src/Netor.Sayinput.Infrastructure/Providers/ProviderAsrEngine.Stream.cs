using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// <see cref="ProviderAsrEngine"/> 的流式会话部分（语音识别/策划/02 §3）。
/// <para>
/// L1 之后剩下的缺口是「会话起点在句末」：<see cref="ProviderAsrEngine.TranscribeAsync"/> 必须拿到完整一段
/// 才能开始，而用户那时已经说完。这里把会话拆出来，让 <c>Listening</c> 期间就能建连并推帧。
/// </para>
/// <para>
/// 是否可流式完全由 manifest 声明决定，不看 <c>providerId</c>（硬约束 3、FR-ASR-13）：
/// 进程内推理、未声明 <c>streaming</c>、已回落到本地兜底，三种情况一律返回 false。
/// </para>
/// </summary>
public sealed partial class ProviderAsrEngine : IStreamingAsrSource
{
    /// <summary>
    /// 当前能否开流式会话。回落期间为 false：那条路走的是进程内引擎，它没有流式能力，
    /// 硬开只会让用户在回落状态下白等一次握手。
    /// </summary>
    public bool CanStream
    {
        get
        {
            var provider = _registry.Active(ProviderSlot.Asr);
            return provider is not null
                && !_usingFallback
                && _stream.State == ProcessState.Ready
                && provider.Capabilities.Streaming;
        }
    }

    /// <summary>
    /// 开一条新会话。构造时不建连，由调用方先 <see cref="IStreamingAsrSession.Push"/> 缓存音频，
    /// 再 <see cref="IStreamingAsrSession.StartAsync"/> 等握手——这样按下的第一秒不会因为等建连而丢。
    /// </summary>
    /// <exception cref="InvalidOperationException">当前不可流式，调用方应先看 <see cref="CanStream"/>。</exception>
    public IStreamingAsrSession CreateSession()
    {
        ThrowIfDisposed();

        var provider = _registry.Active(ProviderSlot.Asr)
            ?? throw new InvalidOperationException("未选择可用的语音供应商，无法开启流式会话。");

        if (!provider.Capabilities.Streaming)
        {
            // 声明不实的门在 CanStream 已经拦过；这里兜底，避免绕过属性直接调用时静默降级。
            throw new InvalidOperationException(
                $"供应商 {provider.Id} 未在 manifest 声明 capabilities.streaming，不能开启流式会话。");
        }

        return new ProviderStreamingSession(_stream, provider, _logger);
    }

    /// <summary>
    /// 流式会话的会话参数：与整段转写一致的语言与热词，保证同一段话两条路径给出的偏置相同。
    /// </summary>
    internal SpeechSessionOptions BuildStreamOptions(string biasContext) => new()
    {
        Language = "zh",
        Hotwords = SplitHotwords(biasContext),
    };
}
