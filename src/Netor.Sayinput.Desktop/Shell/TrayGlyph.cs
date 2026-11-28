using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>托盘图标用当前状态画一帧，不使用 GIF。</summary>
public static class TrayGlyph
{
    public static WindowIcon Create(AppState state)
    {
        var color = state switch
        {
            AppState.Degraded or AppState.Faulted => Colors.IndianRed,
            AppState.Warming => Colors.Goldenrod,
            AppState.Transcribing or AppState.Polishing or AppState.Injecting => Colors.SteelBlue,
            _ => Colors.SeaGreen,
        };
        var bitmap = new RenderTargetBitmap(new PixelSize(32, 32), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.DrawEllipse(new SolidColorBrush(color), null, new Point(16, 16), 10, 10);
        }

        return new WindowIcon(bitmap);
    }
}
