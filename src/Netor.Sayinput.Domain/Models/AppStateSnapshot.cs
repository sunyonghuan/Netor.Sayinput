namespace Netor.Sayinput.Domain.Models;

/// <summary>不可变运行状态快照，供表现层只读订阅。</summary>
public sealed record AppStateSnapshot
{
    public AppState Status { get; init; } = AppState.Bootstrapping;
    public IReadOnlyList<float> Levels { get; init; } = Array.Empty<float>();
    public bool IsSpeaking { get; init; }
    public bool IsModelLoaded { get; init; }
    public int WarmupRemainingSeconds { get; init; }
    public bool IsLlmBusy { get; init; }
    public PanelSnapshot Panel { get; init; } = PanelSnapshot.Empty;
    public InjectOutcome? OutputFailure { get; init; }
    public WarnMessage? Warning { get; init; }
    public RuntimeReport Runtime { get; init; } = RuntimeReport.Ready;
    public Timings? LastTimings { get; init; }
}
