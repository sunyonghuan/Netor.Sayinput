using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Netor.Sayinput.Domain.Models;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>托盘四态描边图标：就绪、说话中、加载中、降级。每帧现画，不用 GIF。</summary>
public static class TrayGlyph
{
    public static WindowIcon Create(AppState state, bool speaking)
    {
        var color = ColorOf(state, speaking);
        var icon = IconOf(state, speaking);
        var bitmap = new RenderTargetBitmap(new PixelSize(32, 32), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.DrawEllipse(null, new Pen(new SolidColorBrush(color), 1.6, null, PenLineCap.Round, PenLineJoin.Round, 10), new Point(16, 16), 13, 13);
            Draw(context, icon, new Point(16, 16), color);
        }

        return new WindowIcon(bitmap);
    }

    public static string Tip(AppState state, bool speaking, string mode)
    {
        var name = speaking
            ? "说话中"
            : state switch
            {
                AppState.Warming => "加载中",
                AppState.Transcribing or AppState.Polishing or AppState.Injecting => "转写中",
                AppState.Degraded or AppState.Faulted => "降级",
                _ => "就绪",
            };
        return "Sayinput · " + name + " · " + mode;
    }

    private static void Draw(DrawingContext context, Geometry icon, Point center, Color color)
    {
        var bounds = icon.Bounds;
        var scale = 14 / Math.Max(bounds.Width, bounds.Height);
        using (context.PushTransform(Matrix.CreateTranslation(-bounds.Center.X, -bounds.Center.Y)
            * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(center.X, center.Y)))
        {
            context.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.6, null, PenLineCap.Round, PenLineJoin.Round, 10), icon);
        }
    }

    private static Color ColorOf(AppState state, bool speaking)
    {
        if (speaking)
        {
            return Color.Parse("#1F6B4A");
        }

        return state switch
        {
            AppState.Degraded or AppState.Faulted => Color.Parse("#DC3535"),
            AppState.Warming => Color.Parse("#C4A35A"),
            AppState.Transcribing or AppState.Polishing or AppState.Injecting => Color.Parse("#3D6B99"),
            _ => Color.Parse("#1F6B4A"),
        };
    }

    private static Geometry IconOf(AppState state, bool speaking)
    {
        if (speaking)
        {
            return ArcIcons.Activity;
        }

        return state switch
        {
            AppState.Warming => ArcIcons.LoaderCircle,
            AppState.Degraded or AppState.Faulted => ArcIcons.TriangleAlert,
            _ => ArcIcons.Mic,
        };
    }
}
