using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 可以边录边推的流式转写会话（语音识别/策划/01 §11、语音识别/策划/02）。
/// <para>
/// 与 <see cref="IAsrEngine"/> 的区别是生命周期：<see cref="IAsrEngine.TranscribeAsync"/> 进一段音频出一次结果，
/// 起点在句末；本会话在 <c>Listening</c> 期间就建立，音频边采边进，用户还没说完就能拿到快照。
/// </para>
/// <para>
/// 实现必须保证 <see cref="Push"/> 不阻塞采集回调：连接尚未就绪时音频进内存缓存，就绪后按序补推，
/// 因此前 1–2 秒的字不会因为握手而丢掉。
/// </para>
/// </summary>
public interface IStreamingAsrSession : IAsyncDisposable
{
    /// <summary>
    /// <see cref="StartAsync"/> 已调用，<see cref="Push"/> 的音频会被接受并在建连后按序补推。
    /// 握手在事件流内部完成，主进程观测不到「已连上」这一刻，故不提供该状态。
    /// </summary>
    bool IsStarted { get; }

    /// <summary>
    /// 建连并开始接收音频。可先 <see cref="Push"/> 再调用：此前推入的帧会在就绪后按序补推。
    /// </summary>
    /// <exception cref="SpeechStreamStartException">子进程或上游建连失败。</exception>
    Task StartAsync(SpeechSessionOptions options, CancellationToken ct);

    /// <summary>
    /// 推入一段采集音频。非阻塞：内部按 40 ms 一帧编码后写入缓存，缓存满则丢弃并累计丢弃数，
    /// 绝不反压采集线程（02 §6.2 T1）。
    /// </summary>
    void Push(ReadOnlySpan<float> samples, int sampleRate);

    /// <summary>下行事件流：<c>Partial</c> 快照、<c>Final</c> 终稿、<c>Failed</c>、<c>Closed</c>。</summary>
    IAsyncEnumerable<SpeechStreamEvent> ReadAsync(CancellationToken ct);

    /// <summary>
    /// 封口：停止接收音频，通知上游本段结束，并等到终稿全部到达。
    /// 成功后事件流随之结束，调用方可按已收到的 <c>Final</c> 拼接整句。
    /// </summary>
    Task SealAsync(CancellationToken ct);
}

/// <summary>
/// 流式会话工厂（语音识别/策划/01 §11）。只在供应商声明了 <c>streaming=true</c> 时可用；
/// 进程内推理与未声明流式的供应商一律返回 false，调用方据此退回 L0/L1 的整段转写。
/// </summary>
public interface IStreamingAsrSource
{
    /// <summary>
    /// 当前能否开流式会话。除 manifest 声明外还要求子进程已就绪且未回落到进程内推理。
    /// </summary>
    bool CanStream { get; }

    /// <summary>
    /// 开一条新会话。只是构造对象，建连由 <see cref="IStreamingAsrSession.StartAsync"/> 完成，
    /// 这样调用方可以先 <see cref="IStreamingAsrSession.Push"/> 缓存音频再等建连，不用卡住采集。
    /// </summary>
    IStreamingAsrSession CreateSession();
}
