using Avalonia;
using Avalonia.Platform;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 悬浮胶囊的落位：工作区水平居中、靠下方。
/// 记忆值是「水平偏移 + 距底距离」（逻辑像素），<c>ui.overlayOffset</c> 存的也是这两个数。
/// <para>
/// 这几个入口都必须带上 <paramref name="inset"/>：窗口比视觉本体大一圈，
/// 「距底距离」指的是本体到底边，不是那块透明画布。
/// </para>
/// </summary>
public static class OverlayPlacement
{
    public static PixelPoint Default(Screen screen, int logicalWidth, int logicalHeight, double inset = 0)
    {
        var area = Span(screen);
        var point = OverlayGeometry.Default(area, screen.Scaling, logicalWidth, logicalHeight, inset);
        return new PixelPoint(point.X, point.Y);
    }

    public static PixelPoint Resolve(
        Screen screen,
        string? offset,
        int logicalWidth,
        int logicalHeight,
        double inset = 0)
    {
        var point = OverlayGeometry.Resolve(Span(screen), screen.Scaling, offset, logicalWidth, logicalHeight, inset);
        return new PixelPoint(point.X, point.Y);
    }

    public static string Format(
        Screen screen,
        PixelPoint position,
        int logicalWidth,
        int logicalHeight,
        double inset = 0) =>
        OverlayGeometry.Format(
            Span(screen),
            screen.Scaling,
            position.X,
            position.Y,
            logicalWidth,
            logicalHeight,
            inset);

    public static AppOptions WithOffset(AppOptions options, string offset) =>
        options with { Ui = options.Ui with { OverlayOffset = offset } };

    public static PixelSpan Span(Screen screen)
    {
        var area = screen.WorkingArea;
        return new PixelSpan(area.X, area.Y, area.Right, area.Bottom);
    }
}
