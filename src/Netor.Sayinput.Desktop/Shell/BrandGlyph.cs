using Avalonia;
using Avalonia.Media;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 品牌图形：麦克风 + 文本插入符，与 <c>res/icons/app.ico</c> 的 A-mic-caret 同比例
/// （见 <c>scripts/new-app-icons.py</c> 的 <c>icon_mic_caret()</c>）。
///
/// 胶囊与托盘在小尺寸下现画这套几何，而不是加载位图：托盘位图会被系统缩到 16 物理像素，
/// 用 PNG 会发虚；深浅任务栏也无法用同一张彩色位图保证对比度。
/// 因此这里只保留形状，颜色由调用方按状态传入（与 05 §2.1 的四态配色一致）。
///
/// 设计坐标系 24×24、描边 1.75，与 Arc 内置符号同一尺度，缩放后线宽与既有图标对齐。
/// 所有比例常量都直接取自图标脚本，改图标时这里必须同步重算。
/// </summary>
public static class BrandGlyph
{
    /// <summary>描边宽度，设计坐标系单位（与 ArcIcons 的 1.75 一致）。</summary>
    public const double StrokeThickness = 1.75;

    /// <summary>麦克风基准单位：图标 canvas 的 0.5704 映射到 24 坐标系后的长度。</summary>
    private const double Unit = 21.3;

    /// <summary>麦克风中心。图标里在 (0.42, 0.50)，这里保持大致居中。</summary>
    private const double MicX = 7.0;
    private const double MicY = 13.0;

    /// <summary>插入符竖线 X：图标中距麦克风中心 0.5698 × unit。</summary>
    private const double CaretX = MicX + 0.5698 * Unit;

    /// <summary>插入符上下横线 Y：图标中距麦克风中心 ±0.4296 × unit。</summary>
    private const double CaretTop = MicY - 0.4296 * Unit;
    private const double CaretBottom = MicY + 0.4296 * Unit;

    /// <summary>插入符横线半长：图标中 ±0.055 canvas，折算 0.0964 × unit。</summary>
    private const double CaretHalfWidth = 0.0964 * Unit;

    private static Geometry? _microphone;
    private static Geometry? _caret;

    /// <summary>麦克风部分：胶囊头、半环托、支杆与底座，全部为开口描边。</summary>
    public static Geometry Microphone => _microphone ??= BuildMicrophone();

    /// <summary>插入符部分：一条竖线加上下两横。</summary>
    public static Geometry Caret => _caret ??= BuildCaret();

    /// <summary>两部分合并后的包围盒，用于让两个部件共用同一个缩放。</summary>
    public static Rect Bounds
    {
        get
        {
            var left = MicX - 0.20 * Unit;
            var right = CaretX + CaretHalfWidth;
            var top = MicY - 0.52 * Unit;
            var bottom = CaretBottom;
            return new Rect(left, top, right - left, bottom - top);
        }
    }

    /// <summary>
    /// 按包围盒等比缩放到 <paramref name="size"/> 并居中画到 <paramref name="center"/>。
    /// 只做几何构造与绘制，不读取位图，因此 AOT 下没有额外的裁剪与解码风险。
    /// </summary>
    public static void Draw(DrawingContext context, Point center, double size, Color color)
    {
        ArgumentNullException.ThrowIfNull(context);
        var bounds = Bounds;
        var scale = size / Math.Max(bounds.Width, bounds.Height);
        var pen = new Pen(
            new SolidColorBrush(color),
            StrokeThickness,
            null,
            PenLineCap.Round,
            PenLineJoin.Round,
            10);
        var transform = Matrix.CreateTranslation(-bounds.Center.X, -bounds.Center.Y)
            * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(center.X, center.Y);
        using (context.PushTransform(transform))
        {
            context.DrawGeometry(null, pen, Microphone);
            context.DrawGeometry(null, pen, Caret);
        }
    }

    private static StreamGeometry BuildMicrophone()
    {
        // 图标脚本：head_w = unit*0.40（半径 0.20），head_h = unit*0.56，
        // 头顶在 center_y - unit*0.52，头底在 center_y + unit*0.04。
        var radius = 0.20 * Unit;
        var left = MicX - radius;
        var right = MicX + radius;
        var top = MicY - 0.52 * Unit;
        var bottom = MicY + 0.04 * Unit;

        // 半环托：yoke_r = unit*0.30，圆心在 center_y - unit*0.16，
        // 起止角 15°/165°，故端点偏移 r*cos15 / r*sin15。
        var yokeRadius = 0.30 * Unit;
        var yokeCenterY = MicY - 0.16 * Unit;
        var yokeOffsetX = 0.2898 * Unit;
        var yokeOffsetY = 0.0776 * Unit;

        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            // 胶囊头：左上 → 顶 → 右上 → 右下 → 底 → 左下，顺时针闭合。
            figure.BeginFigure(new Point(left, top + radius), false);
            figure.ArcTo(new Point(MicX, top), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            figure.ArcTo(new Point(right, top + radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            figure.LineTo(new Point(right, bottom - radius));
            figure.ArcTo(new Point(MicX, bottom), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            figure.ArcTo(new Point(left, bottom - radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            figure.EndFigure(true);

            // 半环托：右下端点 → 正下方 → 左下端点。
            figure.BeginFigure(new Point(MicX + yokeOffsetX, yokeCenterY + yokeOffsetY), false);
            figure.ArcTo(
                new Point(MicX - yokeOffsetX, yokeCenterY + yokeOffsetY),
                new Size(yokeRadius, yokeRadius),
                0,
                false,
                SweepDirection.Clockwise);
            figure.EndFigure(false);

            // 支杆与底座。图标脚本：stem_top = yoke_box 底 - 0.02u（= 0.12u），stem_bottom = +0.17u（= 0.31u）。
            figure.BeginFigure(new Point(MicX, MicY + 0.12 * Unit), false);
            figure.LineTo(new Point(MicX, MicY + 0.31 * Unit));
            figure.EndFigure(false);
            figure.BeginFigure(new Point(MicX - 0.15 * Unit, MicY + 0.31 * Unit), false);
            figure.LineTo(new Point(MicX + 0.15 * Unit, MicY + 0.31 * Unit));
            figure.EndFigure(false);
        }

        return geometry;
    }

    private static StreamGeometry BuildCaret()
    {
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(new Point(CaretX, CaretTop), false);
            figure.LineTo(new Point(CaretX, CaretBottom));
            figure.EndFigure(false);

            figure.BeginFigure(new Point(CaretX - CaretHalfWidth, CaretTop), false);
            figure.LineTo(new Point(CaretX + CaretHalfWidth, CaretTop));
            figure.EndFigure(false);

            figure.BeginFigure(new Point(CaretX - CaretHalfWidth, CaretBottom), false);
            figure.LineTo(new Point(CaretX + CaretHalfWidth, CaretBottom));
            figure.EndFigure(false);
        }

        return geometry;
    }
}
