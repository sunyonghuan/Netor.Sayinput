using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>ASR 引擎。进程内与 HTTP 两种实现由配置选择（04 §2.1）。</summary>
public interface IAsrEngine : IAsyncDisposable
{
    /// <summary>当前健康状态。</summary>
    EngineState State { get; }

    /// <summary>加载模型。可重复调用，已加载则立即返回。并发调用合并为一次。</summary>
    /// <exception cref="AsrLoadException">加载失败。取消时回滚到 <see cref="EngineState.Unloaded"/> 并抛出取消异常。</exception>
    Task WarmupAsync(CancellationToken ct);

    /// <summary>转写一段 16kHz 单声道 float32 音频。实现内部单飞。</summary>
    /// <param name="samples">范围 -1..1。</param>
    /// <param name="biasContext">上下文偏置，空串表示无偏置。</param>
    /// <exception cref="AsrInferenceException">转写失败。不得返回空文本表示成功。</exception>
    Task<TranscriptionResult> TranscribeAsync(
        ReadOnlyMemory<float> samples,
        string biasContext,
        CancellationToken ct);

    /// <summary>释放模型与显存。可重复调用。</summary>
    Task UnloadAsync(CancellationToken ct);
}
