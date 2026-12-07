using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Controls;

/// <summary>
/// 玻璃面板上的两道覆盖层，对应原型里 <c>.panel</c> 的两个伪元素，二者都画在面板坐标系内：
/// <list type="bullet">
/// <item>扫光 sheen：<c>::before</c> 的 <c>linear-gradient(100deg, …)</c> + <c>sheen 1.7s linear infinite</c>，
/// 一道斜向高光从左扫到右，只在 live / busy 时出现。</item>
/// <item>呼吸环 edgePulse：<c>@keyframes edgePulse</c> 在 50% 时加一圈 <c>0 0 0 1px</c> 的主色描边，
/// 只在 live 时出现。</item>
/// </list>
/// <para>
/// 为什么单独做一个控件而不是塞进 Border：Border 的 <see cref="Border.BoxShadow"/> 无法逐帧改，
/// 而 sheen 需要按秒推进位移、edgePulse 需要按秒呼吸；两者又都必须被玻璃的圆角裁掉。
/// 放在面板内容最上层的同一个自绘控件里，一帧算完一起画，且 <c>IsHitTestVisible=false</c> 不影响点按。
/// </para>
/// </summary>
public sealed class PanelOverlay : Control
{
    public static readonly StyledProperty<PanelTone> ToneProperty =
        AvaloniaProperty.Register<PanelOverlay, PanelTone>(nameof(Tone));

    public static readonly StyledProperty<double> SecondsProperty =
        AvaloniaProperty.Register<PanelOverlay, double>(nameof(Seconds));

    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<PanelOverlay, double>(nameof(CornerRadius), 13);

    public static readonly StyledProperty<bool> ReduceMotionProperty =
        AvaloniaProperty.Register<PanelOverlay, bool>(nameof(ReduceMotion));

    public static readonly StyledProperty<OverlayPalette> PaletteProperty =
        AvaloniaProperty.Register<PanelOverlay, OverlayPalette>(nameof(Palette), OverlayPalette.Dark);

    /// <summary>sheen 单圈时长（秒）。原型 <c>sheen 1.7s linear infinite</c>。</summary>
    public const double SheenPeriod = 1.7;

    /// <summary>edgePulse 单圈时长（秒）。原型 <c>edgePulse 1.3s ease-in-out infinite</c>。</summary>
    public const double EdgePulsePeriod = 1.3;

    /// <summary>sheen 峰值透明度。原型 <c>rgba(131,222,192,.16)</c>。</summary>
    public const double SheenAlpha = 0.16;

    /// <summary>edgePulse 峰值透明度。原型 50% 帧的 <c>rgba(131,222,192,.26)</c>。</summary>
    public const double EdgePulseAlpha = 0.26;

    static PanelOverlay()
    {
        AffectsRender<PanelOverlay>(
            ToneProperty,
            SecondsProperty,
            CornerRadiusProperty,
            ReduceMotionProperty,
            PaletteProperty);
        // 覆盖层不参与命中测试：面板上的拖动、双击编辑、按钮点击都必须穿透过去。
        IsHitTestVisibleProperty.OverrideDefaultValue<PanelOverlay>(false);
    }

    public PanelTone Tone
    {
        get => GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public double Seconds
    {
        get => GetValue(SecondsProperty);
        set => SetValue(SecondsProperty, value);
    }

    public double CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public bool ReduceMotion
    {
        get => GetValue(ReduceMotionProperty);
        set => SetValue(ReduceMotionProperty, value);
    }

    public OverlayPalette Palette
    {
        get => GetValue(PaletteProperty);
        set => SetValue(PaletteProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var tone = Tone;
        if (tone is not (PanelTone.Live or PanelTone.Busy))
        {
            return;
        }

        var box = new Rect(Bounds.Size);
        if (box.Width <= 1 || box.Height <= 1)
        {
            return;
        }

        // 覆盖层与玻璃同圆角：圆角值从 Glass 传进来，避免出现「亮片超出圆角」的直角。
        var rounded = new RoundedRect(box, CornerRadius);
        using (context.PushClip(rounded))
        {
            DrawSheen(context, Palette, box);
            if (tone == PanelTone.Live)
            {
                DrawEdgePulse(context, Palette, rounded);
            }
        }
    }

    /// <summary>
    /// 扫光：原型 <c>linear-gradient(100deg,transparent 28%,rgba(131,222,192,.16) 50%,transparent 72%)</c>
    /// 沿 x 平移扫过整块面板。几何见 <see cref="PanelSheen"/>：行程取「玻璃宽 + 光斑投影宽」，
    /// 两端都完全移出边界，因此循环接缝处首尾一帧完全相同，不再出现切断与闪动。
    /// <para>
    /// 减少动画时原型把动画停掉、直接把透明度定在 .35，所以这里画一条静止的斜带而不是完全不画。
    /// 静止位置取相位 0.5，即光斑正在玻璃中间。
    /// </para>
    /// </summary>
    private void DrawSheen(DrawingContext context, OverlayPalette palette, Rect box)
    {
        var progress = ReduceMotion ? 0.5 : Seconds % SheenPeriod / SheenPeriod;
        var frame = PanelSheen.Frame(box.Width, box.Height, progress);
        var opacity = ReduceMotion ? 0.35 / SheenAlpha : 1;

        var brush = new LinearGradientBrush
        {
            // 矩形宽度就是原型 28%→72% 这一段亮带的跨度（见 PanelSheen.BandSpan），
            // 所以停点按「把 0.28–0.72 线性拉伸到 0–1」重映射：
            // 两端透明、正中为峰值，与原型三个停点逐点等价。
            // 若再写回 0.28 / 0.72，亮带会被二次收缩到原来的 0.44 倍，看起来比原型窄得多。
            // 渐变沿光斑本地 x 轴铺开，矩形边界处透明度为 0，所以看不到矩形边缘。
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Colors.Transparent, 0),
                new GradientStop(OverlayPalette.Fade(palette.Accent, SheenAlpha * opacity), 0.5),
                new GradientStop(Colors.Transparent, 1),
            },
        };

        // 矩形以原点为中心：PushTransform 里矩阵左乘先应用，所以先绕原点旋转、再平移到当帧位置。
        var band = new Rect(
            -frame.BandWidth / 2,
            -frame.BandHeight / 2,
            frame.BandWidth,
            frame.BandHeight);

        using (context.PushTransform(
            Matrix.CreateRotation(frame.AngleRadians) * Matrix.CreateTranslation(frame.CenterX, frame.CenterY)))
        {
            context.DrawRectangle(brush, null, band);
        }
    }

    /// <summary>
    /// 呼吸环：原型在 50% 关键帧上把 box-shadow 换成「外扩 1px 的主色圈」，
    /// 所以这不是描边透明度在变，而是一圈 1px 的环在亮起再熄灭。
    /// 用 <c>0.5 − 0.5·cos</c> 对齐 <c>ease-in-out</c> 的呼吸观感。
    /// <para>
    /// 相位取余弦而不是正弦：<c>0.5 + 0.5·sin</c> 在相位 0 处亮度为 0.5 且每圈起步不连续，
    /// 换到 <c>0.5 − 0.5·cos</c> 后相位 0 的亮度恰为 0，周期首尾同值且导数为 0，
    /// 与扫光同一条「接缝必须吻合」的约束。
    /// </para>
    /// </summary>
    private void DrawEdgePulse(DrawingContext context, OverlayPalette palette, RoundedRect rounded)
    {
        var wave = ReduceMotion ? 1 : 0.5 - 0.5 * Math.Cos(Seconds / EdgePulsePeriod * Math.PI * 2);
        var alpha = EdgePulseAlpha * wave;
        if (alpha <= 0.002)
        {
            return;
        }

        var pen = new Pen(new SolidColorBrush(OverlayPalette.Fade(palette.Accent, alpha)), 1);
        // 外扩 1px：把矩形向外各放大 1px 再画，与 box-shadow 的扩散行为一致。
        var outer = rounded.Rect.Inflate(1);
        context.DrawRectangle(null, pen, new RoundedRect(outer, CornerRadius + 1));
    }
}
