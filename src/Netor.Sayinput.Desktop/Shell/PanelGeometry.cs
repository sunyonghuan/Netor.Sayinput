namespace Netor.Sayinput.Desktop.Shell;

/// <summary>面板玻璃卡片中心与胶囊中心重合，透明阴影区域也计入工作区限位。</summary>
public static class PanelGeometry
{
    public static (int X, int Y, bool PinnedLeft) Place(
        PixelSpan area,
        int capsuleX,
        int capsuleY,
        int capsuleWidth,
        int capsuleHeight,
        int panelWidth,
        int panelHeight,
        double scale)
    {
        // PanelWindow.Glass 的留白不对称，窗口坐标需要修正才能让玻璃中心对准胶囊中心。
        var topInset = OverlayGeometry.Physical(18, scale);
        var bottomInset = OverlayGeometry.Physical(32, scale);
        var x = capsuleX + (capsuleWidth - panelWidth) / 2;
        var y = capsuleY + (capsuleHeight - panelHeight) / 2 + (bottomInset - topInset) / 2;
        return (Math.Clamp(x, area.X, Math.Max(area.X, area.Right - panelWidth)),
            Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - panelHeight)), x < area.X);
    }
}
