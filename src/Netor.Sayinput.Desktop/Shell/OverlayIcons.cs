using Avalonia;
using Avalonia.Media;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>图标的具名集合，XAML 里按名字取用，不直接引用几何对象。</summary>
public enum OverlayGlyph
{
    Mic = 0,
    MicLive = 1,
    Spark = 3,
    Send = 4,
    Trash = 5,
    Copy = 6,
    Check = 7,
    Alert = 8,
    Down = 9,
    Close = 10,
}

/// <summary>
/// 一个图标：24×24 设计坐标系里的两组几何——<see cref="Parts"/> 逐条描边，
/// <see cref="Fill"/> 逐条填充，加上原型的描边宽度。
/// <para>
/// 描边与填充分开是因为原型 sprite 里确实混着两种写法：多数 symbol 是 <c>fill="none" stroke</c>，
/// 但 <c>#i-dots</c> 整张是 <c>fill="currentColor"</c>，<c>#i-alert</c> 末尾的圆点也是实心 <c>&lt;circle fill&gt;</c>。
/// 用描边去凑实心点会把半径算错（半径 = 描边宽 / 2，与原型写的 r 对不上），所以两种几何各走各的。
/// </para>
/// </summary>
public readonly record struct IconShape(Geometry[] Parts, double StrokeWidth, Geometry[]? Filled = null)
{
    public IconShape(params Geometry[] parts)
        : this(parts, 2)
    {
    }

    /// <summary>填充几何，空数组表示没有填充。只读属性避免调用方拿到 null。</summary>
    public Geometry[] Fill => Filled ?? [];
}

/// <summary>
/// 悬浮层用到的全部图标，全部由矢量路径现画，不加载任何位图。
/// <para>
/// 不引入图片资源：胶囊与面板要在任意 DPI 与任意系统缩放下保持锐利，位图会被系统缩放得发虚；
/// 而且 Native AOT 下少一条解码路径。路径解析只在静态初始化时发生一次。
/// </para>
/// <para>
/// 路径字符串与 <c>docs/界面原型/胶囊与面板动效.html</c> 里 sprite 的 <c>&lt;symbol&gt;</c> 逐字对应，
/// 换形状时两边必须一起改，否则原型和程序会长得不一样。
/// 全部几何都在 24×24 设计框内，<see cref="Draw"/> 等比缩放并居中，与 SVG 的 <c>viewBox</c> 行为一致，
/// 所以尺寸可以直接照抄原型。
/// </para>
/// </summary>
public static class OverlayIcons
{
    /// <summary>设计坐标系边长。</summary>
    public const double DesignBox = 24;

    public static IconShape Mic { get; } = new(
        Paths(
            "M12 1.6a3.9 3.9 0 0 1 3.9 3.9v5.2a3.9 3.9 0 0 1-7.8 0V5.5A3.9 3.9 0 0 1 12 1.6Z",
            "M4.2 10a7.8 7.8 0 0 0 15.6 0",
            "M12 17.8V22.2",
            "M7 22.4h10"),
        2);

    /// <summary>说话态话筒：多两道声波弧。</summary>
    public static IconShape MicLive { get; } = new(
        Paths(
            "M12 2.4a3 3 0 0 1 3 3v4.6a3 3 0 0 1-6 0V5.4a3 3 0 0 1 3-3Z",
            "M4.8 10.6a7.2 7.2 0 0 0 14.4 0",
            "M12 17.8v3",
            "M8 20.8h8",
            "M2 8.4a11 11 0 0 0 0 7.6",
            "M22 8.4a11 11 0 0 1 0 7.6"),
        2);

    // 原型 ICON.warming 指向 'loader'，但 sprite 里没有 #i-loader 这个 <symbol>，
    // 于是预热态的内圆是空的（只有外圈缺口弧在转）。此处保留原型的现状，不自造加载图标。

    public static IconShape Spark { get; } = new(
        Paths(
            "M9.4 1.2 11.6 6.9 17.3 9.1 11.6 11.3 9.4 17 7.2 11.3 1.5 9.1 7.2 6.9Z",
            "M18.2 13.4 19.3 16.3 22.2 17.4 19.3 18.5 18.2 21.4 17.1 18.5 14.2 17.4 17.1 16.3Z"),
        1.9);

    public static IconShape Send { get; } = new(
        Paths(
            "M4.2 12 20 4.6l-4.3 14.9-3.5-5.1Z",
            "M12.2 14.4 20 4.6"),
        1.75);

    public static IconShape Trash { get; } = new(
        Paths(
            "M4.6 7h14.8",
            "M9.6 7V5.4A1.4 1.4 0 0 1 11 4h2a1.4 1.4 0 0 1 1.4 1.4V7",
            "M6.8 7l.8 11.9A1.5 1.5 0 0 0 9.1 20.3h5.8a1.5 1.5 0 0 0 1.5-1.4L17.2 7"),
        1.75);

    public static IconShape Copy { get; } = new(
        Paths(
            // 原型的 <rect rx="2.2"> 用路径展开：Avalonia 的路径语法没有圆角矩形。
            "M11.2 9H17.8A2.2 2.2 0 0 1 20 11.2V17.8A2.2 2.2 0 0 1 17.8 20H11.2A2.2 2.2 0 0 1 9 17.8V11.2A2.2 2.2 0 0 1 11.2 9Z",
            "M15 6.6V5.6A1.6 1.6 0 0 0 13.4 4H5.6A1.6 1.6 0 0 0 4 5.6v7.8A1.6 1.6 0 0 0 5.6 15h1"),
        1.75);

    public static IconShape Check { get; } = new(
        Paths("M2.6 12.4 9 18.8 21.4 4.8"),
        2.4);
    /// <summary>告警三角。原型第三个元素是 <c>&lt;circle cx="12" cy="18" r="1.3" fill="currentColor"&gt;</c>：
    /// 一个半径 1.3 的实心圆点，不是线段。实心圆走 <see cref="IconShape.Fill"/>，半径就是原型写的 1.3。</summary>
    public static IconShape Alert { get; } = new(
        Paths(
            "M12 1.8 22.2 21.4H1.8Z",
            "M12 8.6v5.6"),
        2,
        [new EllipseGeometry(new Rect(10.7, 16.7, 2.6, 2.6))]);


    /// <summary>回填态的下落箭头。</summary>
    public static IconShape Down { get; } = new(
        Paths(
            "M12 1.8v13",
            "M6 9.4 12 15.4 18 9.4",
            "M3 21.2h18"),
        2.1);

    public static IconShape Close { get; } = new(
        Paths("M6.4 6.4 17.6 17.6", "M17.6 6.4 6.4 17.6"),
        1.85);

    /// <summary>按具名枚举取图标几何，供 XAML 绑定的自绘控件使用。</summary>
    public static IconShape Shape(OverlayGlyph glyph) => glyph switch
    {
        OverlayGlyph.MicLive => MicLive,
        OverlayGlyph.Spark => Spark,
        OverlayGlyph.Send => Send,
        OverlayGlyph.Trash => Trash,
        OverlayGlyph.Copy => Copy,
        OverlayGlyph.Check => Check,
        OverlayGlyph.Alert => Alert,
        OverlayGlyph.Down => Down,
        OverlayGlyph.Close => Close,
        _ => Mic,
    };

    /// <summary>
    /// 按 24×24 设计框等比缩放到 <paramref name="size"/> 并画在 <paramref name="center"/>。
    /// 描边宽度随缩放同比变化，与 SVG 的缺省行为一致。
    /// </summary>
    public static void Draw(DrawingContext context, IconShape icon, Point center, double size, Color color)
    {
        ArgumentNullException.ThrowIfNull(context);
        var scale = size / DesignBox;
        if (scale <= 0 || icon.Parts.Length == 0)
        {
            return;
        }

        var transform = Matrix.CreateTranslation(-DesignBox / 2, -DesignBox / 2)
            * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(center.X, center.Y);
        var pen = new Pen(
            new SolidColorBrush(color),
            icon.StrokeWidth,
            null,
            PenLineCap.Round,
            PenLineJoin.Round,
            10);
        using (context.PushTransform(transform))
        {
            foreach (var part in icon.Parts)
            {
                context.DrawGeometry(null, pen, part);
            }

            if (icon.Fill.Length > 0)
            {
                var fill = new SolidColorBrush(color);
                foreach (var part in icon.Fill)
                {
                    context.DrawGeometry(fill, null, part);
                }
            }
        }
    }


    /// <summary>
    /// 转写态的三点（原型 <c>#i-dots</c>）。三个实心圆，<c>r=2.7</c>，圆心 <c>cx=5.2/12/18.8</c>、<c>cy=12</c>，
    /// 在原型里是静止的——它只是一张图标，动效来自外面那圈缺口弧，所以这里不做任何相位摆动。
    /// </summary>
    public static void DrawDots(DrawingContext context, Point center, double size, Color color)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (size <= 0)
        {
            return;
        }

        var scale = size / DesignBox;
        var brush = new SolidColorBrush(color);
        var radius = 2.7 * scale;
        foreach (var cx in DotCenters)
        {
            context.DrawEllipse(
                brush,
                null,
                new Point(center.X + (cx - DesignBox / 2) * scale, center.Y),
                radius,
                radius);
        }
    }

    /// <summary>三点图标的圆心横坐标（24×24 设计坐标）。</summary>
    private static readonly double[] DotCenters = [5.2, 12, 18.8];

    private static Geometry[] Paths(params string[] data)
    {
        var parts = new Geometry[data.Length];
        for (var i = 0; i < data.Length; i++)
        {
            parts[i] = PathGeometry.Parse(data[i]);
        }

        return parts;
    }
}
