namespace Netor.Sayinput.Desktop.Shell;

/// <summary>工作区矩形，单位是物理像素。</summary>
public readonly record struct PixelSpan(int X, int Y, int Right, int Bottom);

/// <summary>
/// 胶囊偏移按逻辑像素记在工作区右下角。传入的屏幕矩形是物理像素。
/// </summary>
public static class OverlayGeometry
{
    public static (int X, int Y) Default(PixelSpan area, double scale, int logicalWidth, int logicalHeight)
    {
        var margin = Physical(24, scale);
        return (
            area.Right - margin - Physical(logicalWidth, scale),
            area.Bottom - margin - Physical(logicalHeight, scale));
    }

    public static (int X, int Y) Resolve(
        PixelSpan area,
        double scale,
        string? offset,
        int logicalWidth,
        int logicalHeight)
    {
        if (!TryParse(offset, out var dx, out var dy))
        {
            return Default(area, scale, logicalWidth, logicalHeight);
        }

        var x = area.Right - Physical(logicalWidth, scale) - Physical(dx, scale);
        var y = area.Bottom - Physical(logicalHeight, scale) - Physical(dy, scale);
        var snap = Physical(12, scale);
        if (Math.Abs(x - area.X) < snap)
        {
            x = area.X + snap;
        }

        if (Math.Abs(y - area.Y) < snap)
        {
            y = area.Y + snap;
        }

        return (x, y);
    }

    public static string Format(
        PixelSpan area,
        double scale,
        int x,
        int y,
        int logicalWidth,
        int logicalHeight)
    {
        var factor = Scale(scale);
        var dx = Math.Max(0, (int)Math.Round((area.Right - x - Physical(logicalWidth, scale)) / factor));
        var dy = Math.Max(0, (int)Math.Round((area.Bottom - y - Physical(logicalHeight, scale)) / factor));
        return dx + "," + dy;
    }

    public static int Physical(int logical, double scale) =>
        (int)Math.Round(logical * Scale(scale));

    public static double Scale(double scale) => scale <= 0 ? 1 : scale;

    public static bool TryParse(string? offset, out int dx, out int dy)
    {
        dx = 24;
        dy = 24;
        if (string.IsNullOrWhiteSpace(offset))
        {
            return false;
        }

        var parts = offset.Split(',');
        return parts.Length == 2
            && int.TryParse(parts[0], out dx)
            && int.TryParse(parts[1], out dy);
    }
}
