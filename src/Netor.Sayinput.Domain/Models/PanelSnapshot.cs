namespace Netor.Sayinput.Domain.Models;

/// <summary>面板三段文本的只读快照。</summary>
public sealed record PanelSnapshot
{
    public static readonly PanelSnapshot Empty = new();
    public string Frozen { get; init; } = string.Empty;
    public string CleanText { get; init; } = string.Empty;
    public string RawPreview { get; init; } = string.Empty;
    public string? PolishingMode { get; init; }
    public bool IsLowConfidence { get; init; }
    public bool IsEmpty => string.IsNullOrWhiteSpace(Frozen)
                        && string.IsNullOrWhiteSpace(CleanText)
                        && string.IsNullOrWhiteSpace(RawPreview);
}
