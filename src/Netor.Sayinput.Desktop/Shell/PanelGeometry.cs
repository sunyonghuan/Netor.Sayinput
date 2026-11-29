namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 面板默认在胶囊左侧展开，右缘对齐胶囊左缘。
/// 左侧放不下时改贴工作区左缘（05 §3.1）。坐标都是物理像素。
/// </summary>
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
        var gap = OverlayGeometry.Physical(8, scale);
        var edge = OverlayGeometry.Physical(12, scale);
        var x = capsuleX - gap - panelWidth;
        var pinnedLeft = x < area.X + edge;
        if (pinnedLeft)
        {
            x = area.X + edge;
        }

        var maxX = area.Right - edge - panelWidth;
        if (x > maxX)
        {
            x = Math.Max(area.X + edge, maxX);
        }

        var y = capsuleY + capsuleHeight - panelHeight;
        var maxY = area.Bottom - edge - panelHeight;
        if (y > maxY)
        {
            y = maxY;
        }

        if (y < area.Y + edge)
        {
            y = area.Y + edge;
        }

        return (x, y, pinnedLeft);
    }
}
