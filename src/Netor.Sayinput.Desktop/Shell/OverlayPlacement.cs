using Avalonia;
using Avalonia.Platform;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>把胶囊位置记成距工作区右下角的逻辑像素偏移。</summary>
public static class OverlayPlacement
{
    public static PixelPoint Default(Screen screen, int logicalWidth, int logicalHeight)
    {
        var area = Span(screen);
        var point = OverlayGeometry.Default(area, screen.Scaling, logicalWidth, logicalHeight);
        return new PixelPoint(point.X, point.Y);
    }

    public static PixelPoint Resolve(Screen screen, string? offset, int logicalWidth, int logicalHeight)
    {
        var point = OverlayGeometry.Resolve(Span(screen), screen.Scaling, offset, logicalWidth, logicalHeight);
        return new PixelPoint(point.X, point.Y);
    }

    public static string Format(Screen screen, PixelPoint position, int logicalWidth, int logicalHeight) =>
        OverlayGeometry.Format(Span(screen), screen.Scaling, position.X, position.Y, logicalWidth, logicalHeight);

    public static AppOptions WithOffset(AppOptions options, string offset) =>
        options with { Ui = options.Ui with { OverlayOffset = offset } };

    private static PixelSpan Span(Screen screen)
    {
        var area = screen.WorkingArea;
        return new PixelSpan(area.X, area.Y, area.Right, area.Bottom);
    }
}
