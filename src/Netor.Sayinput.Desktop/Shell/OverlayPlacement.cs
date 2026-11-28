using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Netor.Sayinput.Domain.Models;
namespace Netor.Sayinput.Desktop.Shell;

/// <summary>把胶囊位置记成距工作区右下角的偏移，分辨率变化后仍能对齐。</summary>
public static class OverlayPlacement
{
    public static PixelPoint Default(Screen screen)
    {
        var area = screen.WorkingArea;
        var scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        var margin = (int)Math.Round(24 * scale);
        return new PixelPoint(area.Right - margin - (int)Math.Round(64 * scale), area.Bottom - margin - (int)Math.Round(64 * scale));
    }

    public static PixelPoint Resolve(Screen screen, string? offset, int windowWidth, int windowHeight)
    {
        var area = screen.WorkingArea;
        if (!TryParse(offset, out var dx, out var dy))
        {
            return Default(screen);
        }

        var x = area.Right - windowWidth - dx;
        var y = area.Bottom - windowHeight - dy;
        var snappedX = Math.Abs(x - area.X) < 12 ? area.X + 12 : x;
        var snappedY = Math.Abs(y - area.Y) < 12 ? area.Y + 12 : y;
        return new PixelPoint(snappedX, snappedY);
    }

    public static string Format(Screen screen, PixelPoint position, int windowWidth, int windowHeight)
    {
        var area = screen.WorkingArea;
        var dx = Math.Max(0, area.Right - position.X - windowWidth);
        var dy = Math.Max(0, area.Bottom - position.Y - windowHeight);
        return dx + "," + dy;
    }

    public static AppOptions WithOffset(AppOptions options, string offset) =>
        options with { Ui = options.Ui with { OverlayOffset = offset } };

    private static bool TryParse(string? offset, out int dx, out int dy)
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
