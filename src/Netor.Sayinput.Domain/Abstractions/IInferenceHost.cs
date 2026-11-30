using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 进程内推理宿主。持有唯一一份主权重、mmproj 与 LoRA，供转写和整理共享（04 §2.1.1）。
/// HTTP 降级不实现本接口。
/// </summary>
public interface IInferenceHost : IAsyncDisposable
{
    ComputeBackend? ActiveBackend { get; }

    /// <summary>实际生效的设备、显卡层数和线程数。未加载时为空。</summary>
    string ActiveDetail { get; }

    event EventHandler? BackendChanged;

    /// <summary>当前健康状态。</summary>
    EngineState State { get; }

    /// <summary>加载主模型、mmproj 与 LoRA。幂等，并发合并为一次。</summary>
    /// <exception cref="AsrLoadException">加载失败。</exception>
    Task LoadAsync(CancellationToken ct);

    /// <summary>释放权重与显存。幂等。</summary>
    Task UnloadAsync(CancellationToken ct);

    /// <summary>在同一宿主内执行一次推理。宿主内部单飞，转写与文本任务互斥。</summary>
    Task<HostedInferenceResult> InvokeAsync(InferenceRequest request, CancellationToken ct);
}

/// <summary>一次推理请求。派生类型用来区分 LoRA 用途，避免 scale 串味。</summary>
public abstract record InferenceRequest;

/// <summary>音频转写。对应全部 LoRA scale 为 0。</summary>
public sealed record TranscribeRequest(ReadOnlyMemory<float> Samples, string BiasContext) : InferenceRequest;

/// <summary>文本任务。默认整理；提词与提醒必须带上用途，供宿主选择 LoRA。</summary>
public sealed record TextRequest(string Prompt, int MaxTokens, InferencePurpose Purpose = InferencePurpose.Polish)
    : InferenceRequest;

/// <summary>文本任务用途，对应三份 LoRA 的挂载顺序。</summary>
public enum InferencePurpose
{
    /// <summary>多人格整理，LoRA id 为 multi，人格只切换 system 提示词。</summary>
    Polish,

    /// <summary>屏幕提词，LoRA id 为 extract。</summary>
    Extract,

    /// <summary>提醒解析，LoRA id 为 reminder。</summary>
    Reminder,
}

/// <summary>宿主返回的原文、置信度与耗时。整理守卫由引擎在外层处理。</summary>
public sealed record HostedInferenceResult(string Text, double? Confidence, double ElapsedMs);
