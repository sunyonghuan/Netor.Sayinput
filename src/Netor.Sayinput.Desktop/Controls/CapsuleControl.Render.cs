using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Controls;

/// <summary>
/// 胶囊的五层绘制：光晕、圆环、缺口弧、内圆、图标。
/// <para>
/// 单独成 partial 文件：状态与调度（<c>Apply</c>/<c>Advance</c>）和绘制是两件不同的事，
/// 混在一个文件里会超过 400 行上限，也让「哪一层画错了」难以定位。
/// 这里每个 <c>Draw*</c> 只对一帧参数负责，不做任何时间推进。
/// </para>
/// </summary>
public sealed partial class CapsuleControl : Control
{
    private void DrawHalo(DrawingContext context, Color accent, Point center, CapsuleFrame frame)
    {
        if (frame.HaloOpacity <= 0.002)
        {
            return;
        }

        var radius = _metrics.Halo / 2 * frame.HaloScale;
        if (radius <= 0)
        {
            return;
        }

        // 原型 .halo 是 border:2px solid 的空心圆环，不是实心圆盘：
        // 实心会盖住底下的桌面内容，在深色背景上整一块发亮，读起来像一个色块而不是光。
        var pen = new Pen(new SolidColorBrush(OverlayPalette.Fade(accent, frame.HaloOpacity)), _metrics.Stroke);
        context.DrawEllipse(null, pen, center, Math.Max(0.1, radius), Math.Max(0.1, radius));
    }

    private void DrawRing(
        DrawingContext context,
        OverlayPalette palette,
        Color accent,
        Point center,
        CapsuleFrame frame)
    {
        var radius = _metrics.Ring / 2 * Math.Max(0.01, frame.RingScale);

        if (frame.RingGlow > 0.002)
        {
            // 原型是 box-shadow:0 0 16px：从环边向外柔和散开的辉光。
            // 自绘没有模糊通道，用一圈径向渐变（环边满色 → 外缘透明）还原衰减，
            // 比叠几道粗描边更接近真实的 box-shadow。
            DrawSoftGlow(context, accent, center, radius, _metrics.Box * 0.38, frame.RingGlow);
        }

        var opacity = Math.Clamp(frame.RingOpacity, 0, 1);
        if (opacity <= 0.002)
        {
            return;
        }

        var pen = new Pen(new SolidColorBrush(OverlayPalette.Fade(accent, opacity)), _metrics.Stroke);
        context.DrawEllipse(null, pen, center, radius, radius);
    }

    private void DrawArc(DrawingContext context, Color accent, Point center, CapsuleFrame frame)
    {
        var opacity = Math.Clamp(frame.ArcOpacity, 0, 1);
        if (opacity <= 0.002)
        {
            return;
        }

        var radius = _metrics.Arc / 2;

        // 原型 .arc 是 border-top-color + border-right-color 着色。
        // 圆角方框的四条边各占 90°：上边从 -135° 跨到 -45°，右边从 -45° 跨到 +45°，
        // 两条同时着色读作从左上到右下的一段 180° 弧（不是 90°）。
        var start = frame.ArcRotation * Math.PI / 180 - Math.PI * 0.75;
        var pen = new Pen(
            new SolidColorBrush(OverlayPalette.Fade(accent, opacity)),
            _metrics.Stroke,
            null,
            PenLineCap.Round,
            PenLineJoin.Round,
            10);
        context.DrawGeometry(null, pen, Arc(center, radius, start, start + Math.PI));
    }

    private void DrawCore(
        DrawingContext context,
        OverlayPalette palette,
        Point center,
        CapsuleFrame frame)
    {
        var radius = _metrics.Core / 2 * Math.Max(0.01, frame.CoreScale);

        // 内圆不带任何投影与内高光：胶囊只靠描边 + 渐变读作实体。
        // 原型原本那层 box-shadow:0 3px 12px rgba(0,0,0,.5) 会在 36px 外壳外再糊一圈暗边，
        // 视觉上把胶囊「撑大」——那是「胶囊过大」的主因之一，已随尺寸一起去掉。

        // 原型 core 底色 radial-gradient(circle at 50% 30%, #2a3330, #141a18 78%)：
        // 圆心在正中偏上，而不是正中——这决定了内圆是「上面受光」的球面感。
        var fill = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.3, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.3, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.78, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.78, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(palette.CoreTop, 0),
                new GradientStop(palette.CoreBottom, 0.78),
            },
        };
        context.DrawEllipse(fill, null, center, radius, radius);

        // 内圆描边（原型 border:1px solid var(--c)），但改为半透明：
        // 满不透明度的主色在 21px 小圆上偏亮偏硬，与“胶囊靠渐变让人读出实体”的初衷相悖。
        // 透明度放在调色板里而不是写死：高对比模式必须回到不透明，否则描边失去对比度保障。
        // 半径同步乘 CoreScale：原型里 .core 整体缩放（含 border），描边随之变大。
        var border = new Pen(new SolidColorBrush(palette.CoreBorder), Math.Max(1, _metrics.Stroke * 0.5));
        context.DrawEllipse(null, border, center, radius, radius);
    }

    private void DrawGlyph(DrawingContext context, Color accent, Point center, CapsuleFrame frame)
    {
        var iconCenter = new Point(center.X, center.Y + frame.IconOffsetY);
        var color = OverlayPalette.Fade(accent, Math.Clamp(frame.IconOpacity, 0, 1));

        // 图标跟着内圆缩放：原型里 .core svg 就在 .core 内部，coreBreath 缩放整个 .core 时
        // 图标同步变大。不跟着缩放的话，内圆放大时图标相对变小，两个变化互相抵消，
        // 呼吸就读不出来。用同一个 CoreScale，不另外发明一套图标动效。
        var icon = _metrics.Icon * Math.Max(0.01, frame.CoreScale);

        switch (_kind)
        {
            case CapsuleKind.Transcribing:
                // 原型 #i-dots 按 var(--icon) 尺寸渲染（和别的图标同一个 20px 设计框），
                // 不是按内圆 21 渲染。
                OverlayIcons.DrawDots(context, iconCenter, icon, color);
                return;

            case CapsuleKind.Warming:
                // 原型 ICON.warming 指向 #i-loader，但 sprite 里没有这个 symbol，
                // 于是预热态内圆是空的。按原型现状保留空白，不自造图标。
                return;

            case CapsuleKind.Listening:
                OverlayIcons.Draw(context, OverlayIcons.MicLive, iconCenter, icon, color);
                return;

            case CapsuleKind.Polishing:
                OverlayIcons.Draw(context, OverlayIcons.Spark, iconCenter, icon, color);
                return;

            case CapsuleKind.Injecting:
                OverlayIcons.Draw(context, OverlayIcons.Down, iconCenter, icon, color);
                return;

            case CapsuleKind.Ready:
                // 待发送：图标换成发送箭头，和“整理已完成、等按住发送”对应。
                OverlayIcons.Draw(context, OverlayIcons.Send, iconCenter, icon, color);
                return;

            case CapsuleKind.Done:
                OverlayIcons.Draw(context, OverlayIcons.Check, iconCenter, icon, color);
                return;

            case CapsuleKind.Warn:
            case CapsuleKind.Failed:
                OverlayIcons.Draw(context, OverlayIcons.Alert, iconCenter, icon, color);
                return;

            default:
                // 原型待机图标是 #i-mic（普通话筒），不是品牌图形。
                // 胶囊按原型还原，品牌图形保留在托盘与应用图标上（见 AppIdentityTests 的说明）。
                OverlayIcons.Draw(context, OverlayIcons.Mic, iconCenter, icon, color);
                return;
        }
    }

    /// <summary>
    /// 柔光：<paramref name="radius"/> 处为主色满强度，向外 <paramref name="spread"/> 距离淡到全透明。
    /// 用径向渐变的透明度斜坡模拟高斯衰减，替代自绘拿不到的 <c>box-shadow</c> 模糊。
    /// </summary>
    private static void DrawSoftGlow(
        DrawingContext context,
        Color color,
        Point center,
        double radius,
        double spread,
        double opacity)
    {
        var outer = radius + spread;
        if (outer <= 0)
        {
            return;
        }

        var inner = Math.Clamp(radius / outer, 0.01, 0.98);
        var brush = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Colors.Transparent, 0),
                new GradientStop(Colors.Transparent, inner * 0.9),
                new GradientStop(OverlayPalette.Fade(color, opacity), inner),
                new GradientStop(OverlayPalette.Fade(color, opacity * 0.45), (inner + 1) / 2),
                new GradientStop(Colors.Transparent, 1),
            },
        };
        context.DrawEllipse(brush, null, center, outer, outer);
    }

    private static StreamGeometry Arc(Point center, double radius, double from, double to)
    {
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(PointOn(center, radius, from), false);
            figure.ArcTo(
                PointOn(center, radius, to),
                new Size(radius, radius),
                0,
                false,
                SweepDirection.Clockwise);
        }

        return geometry;
    }

    private static Point PointOn(Point center, double radius, double angle) =>
        new(center.X + Math.Cos(angle) * radius, center.Y + Math.Sin(angle) * radius);
}
