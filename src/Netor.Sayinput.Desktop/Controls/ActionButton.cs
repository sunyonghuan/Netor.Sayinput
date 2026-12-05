using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Controls;

/// <summary>
/// 面板底部的动作按钮：26×26 圆角方块，图标严格居中。
/// <para>
/// 不用主题的 Button 模板：Fluent 模板会在 <c>:pointerover</c> 时直接给内部的 ContentPresenter 上色，
/// 优先级高于按钮自身的 Background 绑定，于是自定义配色在悬停时被主题色盖掉；
/// 模板里的 ContentPresenter 还带着 Padding 与对齐规则，15px 的图标会被挤偏一两个像素。
/// 这里模板只留一个不接收命中测试的 ContentPresenter，底色、描边、图标全部自己画，
/// 几何完全由本控件的 Bounds 决定。
/// </para>
/// <para>
/// 尺寸必须在类型上给默认值：模板里没有内容，按钮不会向布局要任何尺寸，
/// 不在类型上写 26 就量成 0×0，看上去像按钮根本没渲染。
/// </para>
/// <para>
/// 弹出动画（原型 <c>@keyframes pop</c>）由 <see cref="PopProgress"/> 驱动：
/// 0 表示还没出现，1 表示完全就位。调用方按按钮序号错开，得到原型的 38ms 级联。
/// </para>
/// </summary>
public sealed class ActionButton : Button
{
    public static readonly StyledProperty<OverlayGlyph> GlyphProperty =
        AvaloniaProperty.Register<ActionButton, OverlayGlyph>(nameof(Glyph));

    public static readonly StyledProperty<double> GlyphSizeProperty =
        AvaloniaProperty.Register<ActionButton, double>(nameof(GlyphSize), 15);

    public static readonly StyledProperty<double> PopProgressProperty =
        AvaloniaProperty.Register<ActionButton, double>(nameof(PopProgress), 1);

    public static readonly StyledProperty<OverlayPalette> PaletteProperty =
        AvaloniaProperty.Register<ActionButton, OverlayPalette>(nameof(Palette), OverlayPalette.Dark);

    private static readonly FuncControlTemplate EmptyTemplate = new((_, _) => new ContentPresenter
    {
        IsHitTestVisible = false,
    });

    static ActionButton()
    {
        AffectsRender<ActionButton>(
            GlyphProperty,
            GlyphSizeProperty,
            PopProgressProperty,
            PaletteProperty,
            IsPressedProperty,
            IsPointerOverProperty,
            IsFocusedProperty);
        // 模板只放一个空的 ContentPresenter：按钮视觉全部在 Render 里画，
        // 模板存在只是为了让 Button 的命中测试、命令管线与键盘激活正常工作。
        TemplateProperty.OverrideDefaultValue<ActionButton>(EmptyTemplate);
        WidthProperty.OverrideDefaultValue<ActionButton>(26);
        HeightProperty.OverrideDefaultValue<ActionButton>(26);
        MinWidthProperty.OverrideDefaultValue<ActionButton>(0);
        MinHeightProperty.OverrideDefaultValue<ActionButton>(0);
        PaddingProperty.OverrideDefaultValue<ActionButton>(default(Thickness));
        // 内容对齐不必在这里设：模板里的 ContentPresenter 不参与命中测试也不显示任何内容，
        // 图标位置完全由 Render 里按 Bounds 中心计算，模板的默认对齐影响不到它。
        CursorProperty.OverrideDefaultValue<ActionButton>(new Cursor(StandardCursorType.Hand));
    }

    public OverlayGlyph Glyph
    {
        get => GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// <summary>图标设计框边长，默认 15（与原型 <c>.acts button svg</c> 同值）。</summary>
    public double GlyphSize
    {
        get => GetValue(GlyphSizeProperty);
        set => SetValue(GlyphSizeProperty, value);
    }

    /// <summary>弹出进度 0–1。0 时不可见且缩到 .82，1 时完全就位。</summary>
    public double PopProgress
    {
        get => GetValue(PopProgressProperty);
        set => SetValue(PopProgressProperty, value);
    }

    public OverlayPalette Palette
    {
        get => GetValue(PaletteProperty);
        set => SetValue(PaletteProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var pop = Math.Clamp(PopProgress, 0, 1);
        if (pop <= 0.001)
        {
            return;
        }

        // 原型 pop：from{opacity:0;transform:scale(.82)} to{opacity:1;transform:none}
        var scale = 0.82 + 0.18 * pop;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        using (context.PushTransform(
                   Matrix.CreateTranslation(-center.X, -center.Y)
                   * Matrix.CreateScale(scale, scale)
                   * Matrix.CreateTranslation(center.X, center.Y)))
        {
            using (context.PushOpacity(pop))
            {
                var palette = Palette;
                var hovered = IsPointerOver && !IsPressed;
                var fill = new SolidColorBrush(hovered ? palette.ActionHoverFill : palette.ActionFill);
                var stroke = new SolidColorBrush(hovered ? palette.ActionHoverBorder : palette.ActionBorder);
                // 悬停时图标换成品牌色：这是原型里唯一一处明确的「可点」提示。
                var ink = hovered ? palette.Accent : palette.ActionInk;
                var rect = new RoundedRect(new Rect(Bounds.Size), 7);
                context.DrawRectangle(fill, new Pen(stroke, 1), rect);

                // 图标画在按钮几何中心，唯一输入是 Bounds，不受任何模板内边距影响。
                OverlayIcons.Draw(
                    context,
                    OverlayIcons.Shape(Glyph),
                    center,
                    GlyphSize,
                    OverlayPalette.Fade(ink, IsPressed ? 0.72 : 1));

                if (IsFocused)
                {
                    // 焦点环收在内侧 1px：悬浮窗里让环溢出会盖到相邻按钮上。
                    var ring = new RoundedRect(new Rect(1, 1, Bounds.Width - 2, Bounds.Height - 2), 6);
                    var brush = new SolidColorBrush(OverlayPalette.Fade(palette.Accent, 0.55));
                    context.DrawRectangle(null, new Pen(brush, 1), ring);
                }
            }
        }
    }
}
