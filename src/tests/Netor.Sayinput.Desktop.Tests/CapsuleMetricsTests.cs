using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 胶囊尺寸组：设置里的一个数字要同时决定六层尺寸，且比例恒定。
/// 回归背景：以前只改外框宽度，内外层比例散掉，圆环被挤到一侧或内圆吃掉图标留白。
/// </summary>
[TestClass]
public sealed class CapsuleMetricsTests
{
    [TestMethod]
    public void 基准36_与原型取值一致()
    {
        var metrics = CapsuleMetrics.For(36);

        // 原型 .stage 的 --box/--halo/--arc/--ring/--core/--icon。
        Assert.AreEqual(36, metrics.Box, 0.001);
        Assert.AreEqual(32, metrics.Halo, 0.001);
        Assert.AreEqual(30, metrics.Arc, 0.001);
        Assert.AreEqual(27, metrics.Ring, 0.001);
        Assert.AreEqual(21, metrics.Core, 0.001);
        Assert.AreEqual(20, metrics.Icon, 0.001);
    }

    [TestMethod]
    public void 话筒几乎撑满内圆()
    {
        // 用户反馈「话筒太小、留一圈空」：原型把图标从 17 放大到 20，内圆 21。
        // 差值限定在 1–2px，超过就不再是「撑满」，小于 1 会压到内圆描边上。
        var metrics = CapsuleMetrics.Default;
        var gap = metrics.Core - metrics.Icon;

        Assert.IsTrue(gap >= 1, $"图标与内圆的留白只有 {gap:0.##}，会压到描边");
        Assert.IsTrue(gap <= 2, $"图标与内圆的留白有 {gap:0.##}，看起来仍然没撑满");
    }

    [TestMethod]
    public void 等比缩放_内外层比例保持()
    {
        var small = CapsuleMetrics.For(32);
        var large = CapsuleMetrics.For(84);

        // 内圆与外框的比值在所有尺寸下都必须相同，否则内圆会挤掉图标的留白。
        Assert.AreEqual(small.Core / small.Box, large.Core / large.Box, 1e-9);
        Assert.AreEqual(small.Icon / small.Core, large.Icon / large.Core, 1e-9);
    }

    [TestMethod]
    public void 图标永远小于内圆()
    {
        foreach (var size in new[] { 32, 36, 42, 64, 96 })
        {
            var metrics = CapsuleMetrics.For(size);
            Assert.IsTrue(metrics.Icon < metrics.Core, $"{size} 下图标必须小于内圆，否则会贴边");
        }
    }

    [TestMethod]
    public void 超出范围被夹住()
    {
        Assert.AreEqual(CapsuleMetrics.For(32).Box, CapsuleMetrics.For(8).Box, 0.001);
        Assert.AreEqual(CapsuleMetrics.For(96).Box, CapsuleMetrics.For(300).Box, 0.001);
    }

    /// <summary>
    /// 回归：窗口曾写死 48，而圆环柔光在基准下画到半径 28.125，
    /// 每边被裁约 4px，用户看到「阴影边界像被切掉一道」。
    /// 这里按绘制公式反算窗口必须覆盖的最大半径，全量程都要过。
    /// </summary>
    [TestMethod]
    public void 窗口容得下最大绘制半径_任意尺寸都不裁切()
    {
        foreach (var size in new[] { 32, 36, 41, 48, 64, 84, 96 })
        {
            var metrics = CapsuleMetrics.For(size);
            var halfWindow = metrics.WindowSide / 2.0;

            // 光晕环：描边中线在外，再加半个描边才是外缘。
            var haloOuter = metrics.Halo / 2 * CapsuleMetrics.HaloPeakScale + metrics.Stroke / 2;
            // 圆环柔光：环边向外渐变到透明，扩散距离按外框比例。
            var glowOuter = metrics.Ring / 2 * CapsuleMetrics.RingPeakScale
                + metrics.Box * CapsuleMetrics.GlowSpread;
            // 待机圆环：外扩到 1.30，比说话脉动的 1.07 大得多。
            var idleOuter = metrics.Ring / 2 * CapsuleMetrics.RingIdlePeakScale + metrics.Stroke / 2;

            Assert.IsTrue(
                halfWindow >= haloOuter,
                $"{size}：窗口半宽 {halfWindow:0.##} 容不下光晕外缘 {haloOuter:0.##}，外圈会被切");
            Assert.IsTrue(
                halfWindow >= glowOuter,
                $"{size}：窗口半宽 {halfWindow:0.##} 容不下柔光外缘 {glowOuter:0.##}，阴影会被切");
            Assert.IsTrue(
                halfWindow >= idleOuter,
                $"{size}：窗口半宽 {halfWindow:0.##} 容不下待机圆环外缘 {idleOuter:0.##}，波纹会被切");
        }
    }

    /// <summary>窗口必须比本体大，否则光晕没有立足之处。</summary>
    [TestMethod]
    public void 窗口比安全边界大_给光晕留位置()
    {
        var metrics = CapsuleMetrics.For(36);

        Assert.IsTrue(metrics.WindowSide > metrics.Box);
        Assert.IsTrue(metrics.WindowSide >= metrics.Halo);
    }

    /// <summary>
    /// 透明边是「窗口边长减本体」的一半，落位要按它回补。
    /// 必须是正数：为 0 就说明窗口没有给光晕留位置。
    /// </summary>
    [TestMethod]
    public void 透明边等于窗口与本体的半差()
    {
        foreach (var size in new[] { 32, 36, 41, 96 })
        {
            var metrics = CapsuleMetrics.For(size);
            Assert.AreEqual((metrics.WindowSide - metrics.Box) / 2, metrics.AnchorInset, 1e-9);
            Assert.IsTrue(metrics.AnchorInset > 0, $"{size}：透明边必须为正，否则光晕无处可画");
        }
    }

    /// <summary>偶数边长让圆心落在整数像素上，细描边不会被半像素采样糊开。</summary>
    [TestMethod]
    public void 窗口边长始终为偶数()
    {
        foreach (var size in new[] { 32, 33, 36, 41, 55, 77, 96 })
        {
            Assert.AreEqual(0, CapsuleMetrics.For(size).WindowSide % 2, $"{size} 的窗口边长是奇数");
        }
    }

    [TestMethod]
    public void 描边有下限_小尺寸不糊成灰线()
    {
        Assert.IsTrue(CapsuleMetrics.For(32).Stroke >= 1.4);
    }
}
