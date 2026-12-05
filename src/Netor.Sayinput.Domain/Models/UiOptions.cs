namespace Netor.Sayinput.Domain.Models;

/// <summary>悬浮界面配置，对应 07 §2.2 的 ui 对象。</summary>
public sealed record UiOptions
{
    public bool OverlayEnabled { get; init; } = true;

    /// <summary>
    /// 胶囊尺寸（逻辑像素）。默认 36 = 原型的基准形态。
    /// <para>
    /// 以前默认 48，比原型大一圈。用户反馈“胶囊偏大”，且 48 会让内圆与话筒都放大到
    /// 逼近窗口边界，看上去像一个按钮而不是一个小小的悬浮指示器。
    /// </para>
    /// </summary>
    public int OverlaySizePx { get; init; } = 36;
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
