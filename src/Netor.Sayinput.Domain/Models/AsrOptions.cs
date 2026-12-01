namespace Netor.Sayinput.Domain.Models;

/// <summary>语音识别（ASR）配置，对应 07 §2.2 的 asr 对象。</summary>
public sealed record AsrOptions
{
    public AsrEngineKind Engine { get; init; } = AsrEngineKind.InProcess;
    public string ModelPath { get; init; } = "models/Qwen3-ASR-1.7B-GGUF/Qwen3-ASR-1.7B-IQ4_NL.gguf";
    public string MmprojPath { get; init; } = "models/Qwen3-ASR-1.7B-GGUF/mmproj-Qwen3-ASR-1.7B-Q8_0.gguf";
    public int ContextSize { get; init; } = 4096;
    public int MaxConcurrency { get; init; } = 1;
    public ComputeBackend Backend { get; init; } = ComputeBackend.Auto;
    public int GpuLayers { get; init; } = 99;
    public string? DeviceId { get; init; }
    public int CpuThreads { get; init; } = 0;
    public double MinConfidence { get; init; } = 0.6;
    public bool ChineseEnglishOnly { get; init; } = true;
    public string Language { get; init; } = "Chinese";
    public bool WarmupOnStart { get; init; } = true;

    // 供应商选择不在此处：唯一来源是 AppOptions.Provider.Active["asr"]（05 §7.3、07 §2.2）。

    // HTTP 降级专用（保留以兼容旧配置）
    // HTTP 降级专用（保留以兼容旧配置）
    public int HttpPort { get; init; } = 8901;
    public string? HttpServerExecutable { get; init; }
}
