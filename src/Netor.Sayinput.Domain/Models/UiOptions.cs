namespace Netor.Sayinput.Domain.Models;

/// <summary>悬浮界面配置，对应 07 §2.2 的 ui 对象。</summary>
public sealed record UiOptions
{
    public bool OverlayEnabled { get; init; } = true;
    public int OverlaySizePx { get; init; } = 48;
    public string? OverlayOffset { get; init; }
    public bool PanelEnabled { get; init; } = true;
    public int PanelMaxHeight { get; init; } = 240;
    public int? PanelFontPx { get; init; }
    public string PanelTint { get; init; } = "E6ECEFF5";
    public IReadOnlyList<int> PanelTextRgb { get; init; } = [34, 139, 34];
    public IReadOnlyList<int> PanelRawTextRgb { get; init; } = [0, 0, 0];
    public IReadOnlyList<int> PanelHintTextRgb { get; init; } = [160, 160, 160];
    public IReadOnlyList<int> PanelLowConfRgb { get; init; } = [220, 53, 53];
    public string ReduceMotion { get; init; } = "System";
}
