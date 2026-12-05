namespace Netor.Sayinput.Domain.Models;

/// <summary>面板三段文本的只读快照。</summary>
/// <summary>面板三段文本的只读快照。</summary>
public sealed record PanelSnapshot
{
    public static readonly PanelSnapshot Empty = new();
    public string Frozen { get; init; } = string.Empty;
    public string CleanText { get; init; } = string.Empty;
    public string RawPreview { get; init; } = string.Empty;
    public string? PolishingMode { get; init; }
    public bool IsLowConfidence { get; init; }

    /// <summary>
    /// 本段尚未定稿的预览文本，覆盖式（不拼接）。接在 <see cref="CleanText"/> 之后显示，
    /// 只有视觉效果，不进缓冲、不参与命令词与回填（04 §4.2.2）。
    /// </summary>
    public string PreviewText { get; init; } = string.Empty;

    /// <summary>是否正在出声（已有一段草稿在路上）。预览层的显隐只看它，不看长度。</summary>
    public bool IsPreviewing { get; init; }

    /// <summary>
    /// 面板有没有文字。<b>不含</b> <see cref="PreviewText"/>：
    /// 草稿一变就会让「在采集」的判据闪烁，并让胶囊在说完之前跳成待发送态。
    /// </summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Frozen)
                        && string.IsNullOrWhiteSpace(CleanText)
                        && string.IsNullOrWhiteSpace(RawPreview);
}