namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 悬浮胶囊的一组尺寸，逐项对应原型的
/// <c>--box / --halo / --arc / --ring / --core / --icon</c>
/// （见 <c>docs/界面原型/胶囊与面板动效.html</c> 的 <c>.stage</c>）。
/// <para>
/// 基准 36 是原型的标准形态：外圈光晕 32、缺口弧 30、圆环 27、内圆 21、话筒 20。
/// 用户反馈过「胶囊偏大」，原型因此把整组从 42/38/36/32/24/17 收到这一组，
/// 并把话筒放大到 20——图标几乎撑满内圆（21），而不是缩在中间留一圈空。
/// </para>
/// <para>
/// 设置里的「胶囊尺寸」按相对 36 的比例等比缩放整组，而不是只改外框——
/// 只改外框会让内外层比例散掉，圆环被挤到一侧或者内圆吃掉图标留白。
/// </para>
/// </summary>
public readonly record struct CapsuleMetrics(
    double Box,
    double Halo,
    double Arc,
    double Ring,
    double Core,
    double Icon,
    double Stroke,
    int WindowSide)
{
    /// <summary>原型的安全边界边长。</summary>
    public const double BaseBox = 36;

    public const double BaseHalo = 32;

    public const double BaseArc = 30;

    public const double BaseRing = 27;

    public const double BaseCore = 21;

    /// <summary>
    /// 话筒图标的设计框。20 与内圆 21 只差 1：原型的 <c>.core svg</c> 是
    /// <c>width:var(--icon)</c> 且 <c>overflow:visible</c>，笔迹本来就压在圆的边缘上。
    /// </summary>
    public const double BaseIcon = 20;

    /// <summary>圆环与光晕的描边宽度。</summary>
    public const double BaseStroke = 2;

    /// <summary>
    /// 光晕环（<c>.halo</c>）的最大缩放倍数：成功闪光 <c>okBurst</c> 一次性外扩到 1.5。
    /// 说话 / 告警的 <c>haloVoice</c> 只到 1.06，失败态 1.6 作用在同一条 <c>Lerp</c> 上，
    /// 因此 1.5 是全状态下的峰值。
    /// </summary>
    public const double HaloPeakScale = 1.5;

    /// <summary>圆环脉动 <c>ringPulse</c> 的峰值：三角波在 .93 → 1.07 之间往返。</summary>
    public const double RingPeakScale = 1.07;

    /// <summary>
    /// 待机圆环 <c>ringRise</c> 的峰值：从 0.80 外扩到 1.30（与原型 .2 → 1 有意不同，
    /// 理由见策划 01：原区间整圈藏在不透明内圆底下）。
    /// <para>
    /// 单独给出是因为它比 <see cref="RingPeakScale"/> 大得多：窗口若仍按 1.07 估算，
    /// 待机波纹的外缘就会被边长切成一道直边。
    /// </para>
    /// </summary>
    public const double RingIdlePeakScale = 1.30;

    /// <summary>
    /// 圆环柔光的扩散距离，相对 <see cref="Box"/> 的倍数。
    /// 对应 <see cref="Controls.CapsuleControl"/> 里 <c>DrawSoftGlow</c> 的 <c>spread</c>：
    /// 原型是 <c>box-shadow:0 0 16px</c>，这里按外框比例给，缩放时衰减形状保持一致。
    /// </summary>
    public const double GlowSpread = 0.38;

    /// <summary>
    /// 抗锯齿余量：光晕以渐变淡到全透明收尾，最外一像素的覆盖率接近 0。
    /// 窗口刚好等于几何半径时，抗锯齿过渡会被切掉，外缘出现一道硬边——
    /// 留 1 逻辑像素把这条过渡收进窗口内。
    /// </summary>
    public const double GlowPad = 1;

    /// <summary>
    /// 基准尺寸下的窗口边长。由实际最大绘制半径推出，不是手写值：
    /// <c>圆环柔光 27/2×1.07 + 36×0.38 = 28.125</c>，加抗锯齿余量后向上取整到偶数边长 60。
    /// <para>
    /// 早期这里写的是 48，注释按「光晕 1.5 × 32 = 48」估的，漏算了圆环柔光——
    /// 而柔光 28.125 才是真正画得最远的那一层，48 的窗口每边切掉约 4px，
    /// 用户看到的就是「阴影边界像被切掉」。
    /// </para>
    /// </summary>
    public const int BaseWindowSide = 60;

    /// <summary>
    /// 设置里的尺寸下限与上限，与 <c>ui.overlaySizePx</c> 的校验范围一致。
    /// <para>
    /// 注意基准与下限不是同一个数：基准 36 是原型尺寸，小于 36 仍按比例等比缩小，
    /// 只是比例与原型一致，内圆与图标的相对大小不会散。
    /// </para>
    /// </summary>
    public const double MinSize = 32;

    public const double MaxSize = 96;

    public static CapsuleMetrics Default { get; } = For(BaseBox);

    /// <summary>
    /// 窗口比胶囊本体多出来的透明边（逻辑像素，单边）。
    /// <para>
    /// 窗口是正方形画布，比视觉本体大一圈纯粹是为了不裁切光晕；
    /// 落位时这段透明边不该算进「距底距离」，否则胶囊会因为窗口变大而离底边更远。
    /// </para>
    /// </summary>
    public double AnchorInset => (WindowSide - Box) / 2;

    public static CapsuleMetrics For(double sizePx)
    {
        var ratio = Math.Clamp(sizePx, MinSize, MaxSize) / BaseBox;

        // 描边不参与等比缩放的下限：小尺寸时 2 × 0.89 = 1.78 已经够细，
        // 再细在 100% 缩放下会糊成一条半透明灰线。
        var stroke = Math.Max(1.4, BaseStroke * ratio);
        var box = BaseBox * ratio;

        // 窗口必须容下「所有状态里画得最远的那一层」，否则外缘被裁成一条直边。
        // 候选有三层：光晕环（描边中线再加半个描边）、说话柔光与待机圆环（向外渐变 / 外扩）。
        // 待机圆环 1.30 倍数下外缘只有 18.55，远小于柔光的 28.125，通常是柔光领先；
        // 但仍按两者的较大值取，免得以后调大待机峰值时窗口静默地不够用。
        var haloOuter = BaseHalo * ratio / 2 * HaloPeakScale + stroke / 2;
        var glowOuter = BaseRing * ratio / 2 * RingPeakScale + box * GlowSpread;
        var idleOuter = BaseRing * ratio / 2 * RingIdlePeakScale + stroke / 2;
        var reach = Math.Max(haloOuter, Math.Max(glowOuter, idleOuter)) + GlowPad;

        // 偶数边长：圆心落在整数像素上，1–2px 的描边才不会被半像素采样糊开。
        var side = 2 * (int)Math.Ceiling(reach);

        return new CapsuleMetrics(
            box,
            BaseHalo * ratio,
            BaseArc * ratio,
            BaseRing * ratio,
            BaseCore * ratio,
            BaseIcon * ratio,
            stroke,
            side);
    }
}
