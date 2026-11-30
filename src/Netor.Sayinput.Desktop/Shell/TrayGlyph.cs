using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Netor.Sayinput.Domain.Models;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 托盘四态描边图标：就绪、说话中、加载中、降级。每帧现画，不用 GIF。
///
/// 就绪态画品牌图形 <see cref="BrandGlyph"/>（麦克风 + 插入符），与窗口图标和
/// <c>res/icons/app.ico</c> 同源；加载、转写、降级保留 Arc 语义符号（加载环、活动、
/// 告警），让「正在做什么」一眼可辨，而不是所有状态都长成静默的品牌标。
/// </summary>
public static class TrayGlyph
{
    public static WindowIcon Create(AppState state, bool speaking)
    {
        var color = ColorOf(state, speaking);
        var bitmap = new RenderTargetBitmap(new PixelSize(32, 32), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.DrawEllipse(null, new Pen(new SolidColorBrush(color), 1.6, null, PenLineCap.Round, PenLineJoin.Round, 10), new Point(16, 16), 13, 13);
            if (UsesBrandMark(state, speaking))
            {
                BrandGlyph.Draw(context, new Point(16, 16), 14, color);
            }
            else
            {
                DrawGlyph(context, SymbolOf(state), new Point(16, 16), color);
            }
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
        return WindowTitles.Product + " · " + name + " · " + mode;
    }

    /// <summary>
    /// 就绪与说话态用品牌图形（说话态的差异由颜色表达）；其余状态换成语义符号。
    /// 判定集中在这一个方法，避免「图标」与「提示气泡文案」两处各自维护状态名单。
    /// </summary>
    private static bool UsesBrandMark(AppState state, bool speaking) =>
        speaking || SymbolOf(state) is null;

    /// <summary>非就绪状态的符号；就绪返回 <c>null</c>（此时画品牌图形）。</summary>
    private static Geometry? SymbolOf(AppState state) =>
        state switch
        {
            AppState.Warming => ArcIcons.LoaderCircle,
            AppState.Transcribing or AppState.Polishing or AppState.Injecting => ArcIcons.Activity,
            AppState.Degraded or AppState.Faulted => ArcIcons.TriangleAlert,
            _ => null,
        };

    private static void DrawGlyph(DrawingContext context, Geometry? icon, Point center, Color color)
    {
        if (icon is null)
        {
            return;
        }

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
}
