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

    /// <summary>
    /// 回填失败但文本已经写进系统剪贴板。表现层据此区分「已复制，去手动粘贴」和「连复制都没成功」：
    /// 两者原先都落到 <see cref="OutputFailure"/>，文案只能报“发送失败”，用户拿不到可粘贴的内容。
    /// </summary>
    public bool OutputCopiedToClipboard { get; init; }

    /// <summary>
    /// 上一句转写失败的原因码（<c>DropReason</c> 的名字）。面板据此给一句可见提示：
    /// 以前失败只进日志，面板看起来就是「有面板没文字」，用户无法判断是没听到还是引擎挂了。
    /// </summary>
    public string? TranscriptionFailure { get; init; }

    /// <summary>转写失败的补充说明（异常类型名 / 供应商原文）。只用于提示与排查。</summary>
    public string? TranscriptionFailureDetail { get; init; }
    public WarnMessage? Warning { get; init; }
    public RuntimeReport Runtime { get; init; } = RuntimeReport.Ready;
    public Timings? LastTimings { get; init; }
}
