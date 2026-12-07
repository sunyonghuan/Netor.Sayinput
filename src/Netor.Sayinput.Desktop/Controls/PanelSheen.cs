namespace Netor.Sayinput.Desktop.Controls;

/// <summary>
/// 面板扫光（sheen）的几何。原型是
/// <c>linear-gradient(100deg,transparent 28%,rgba(131,222,192,.16) 50%,transparent 72%)</c>
/// 配 <c>sheen 1.7s linear infinite</c>：一道接近竖直、顶端向右偏的宽光斑从左扫到右。
/// <para>
/// 为什么把几何抽成纯函数：「循环时不切断、不闪」这一性质完全由几何决定（两端必须完全移出玻璃），
/// 与绘制无关，所以可以脱离渲染上下文用单元测试守住，不必靠肉眼比对截图。
/// </para>
/// <para>
/// 无缝的做法不是让光斑在玻璃内部来回，也不是渐变淡入淡出，而是把行程放大到
/// 「玻璃宽度 + 光斑自身的水平投影宽度」：周期起点时整道光斑正好贴在左边界之外，
/// 周期终点时正好贴在右边界之外，两端落在玻璃上的透明度都是 0，
/// 于是接缝处首尾两帧完全相同，循环看起来是连续播放。
/// 代价是同样 1.7 s 走完一圈，扫光速度比原型快约 20%；这比每圈闪一次更可接受。
/// </para>
/// <para>
/// 倾角来自 CSS <c>100deg</c>：渐变轴相对「向上」顺时针转 100°，即指向右偏下 10°。
/// 光斑是渐变的等值线，垂直于渐变轴，所以它在屏幕上呈「/」走向：偏离竖直 10°、顶端向右偏。
/// 旧实现用 <c>(0,1)→(1,0)</c> 的 45° 轴近似，是「光带看起来过宽、过斜」的来源。
/// </para>
/// </summary>
public static class PanelSheen
{
    /// <summary>渐变轴相对竖直方向的倾角（度）。CSS <c>100deg</c> 即偏离 10°。</summary>
    public const double TiltDegrees = 10;

    /// <summary>原型起亮到归零的相对停点差（0.72 − 0.28）。</summary>
    public const double BandSpan = 0.44;

    /// <summary>光斑在竖直方向多留的余量（逻辑像素），避免圆角与抗锯齿边缘露缝。</summary>
    private const double CoverSlack = 8;

    private static readonly double _radians = TiltDegrees * Math.PI / 180;

    /// <summary>CSS 渐变轴长度：<c>|W·sin θ| + |H·cos θ|</c>，θ = 100°。</summary>
    public static double AxisLength(double panelWidth, double panelHeight) =>
        panelWidth * Math.Cos(_radians) + panelHeight * Math.Sin(_radians);

    /// <summary>
    /// 取某一时刻的光斑参数，全部在面板坐标系内（左上角为原点、y 向下）。
    /// </summary>
    /// <param name="panelWidth">玻璃宽度（逻辑像素）。</param>
    /// <param name="panelHeight">玻璃高度（逻辑像素）。</param>
    /// <param name="progress">0–1 的循环相位：0 为刚完全移出左边界，1 为刚到整个移出右边界。</param>
    public static SheenFrame Frame(double panelWidth, double panelHeight, double progress)
    {
        var cos = Math.Cos(_radians);
        var sin = Math.Sin(_radians);
        var bandWidth = BandSpan * AxisLength(panelWidth, panelHeight);

        // 光斑高度要盖满玻璃，再加上自身倾斜带来的高差；
        // 这样旋转后的水平投影宽度才等于下面这个 extentX，行程才能算准。
        var bandHeight = panelHeight / cos + bandWidth * sin / cos + CoverSlack;
        var extentX = bandWidth * cos + bandHeight * sin;

        var travel = panelWidth + extentX;
        var centerX = -extentX / 2 + travel * progress;
        return new SheenFrame(centerX, panelHeight / 2, bandWidth, bandHeight, _radians);
    }
}

/// <summary>
/// 一道扫光的绘制参数。旋转角取正值：屏幕 y 向下，正角在视觉上是顺时针，
/// 光斑顶端因此向右偏，走向如「/」，与 CSS 100deg 的等宽线一致。
/// </summary>
/// <param name="CenterX">光斑中心的横坐标。</param>
/// <param name="CenterY">光斑中心的纵坐标。</param>
/// <param name="BandWidth">光斑自身宽度（沿渐变轴方向）。</param>
/// <param name="BandHeight">光斑自身高度（垂直于渐变轴方向）。</param>
/// <param name="AngleRadians">光斑相对竖直方向的旋转角。</param>
public readonly record struct SheenFrame(
    double CenterX,
    double CenterY,
    double BandWidth,
    double BandHeight,
    double AngleRadians)
{
    /// <summary>光斑旋转后在水平方向上的投影宽度。</summary>
    public double ExtentX =>
        BandWidth * Math.Cos(AngleRadians) + BandHeight * Math.Abs(Math.Sin(AngleRadians));

    /// <summary>光斑水平投影的左边界。循环终点该值为玻璃宽度（恰好贴住玻璃右边界）。</summary>
    public double Left => CenterX - ExtentX / 2;

    /// <summary>光斑水平投影的右边界。循环起点该值为 0（恰好贴住玻璃左边界）。</summary>
    public double Right => CenterX + ExtentX / 2;
}
