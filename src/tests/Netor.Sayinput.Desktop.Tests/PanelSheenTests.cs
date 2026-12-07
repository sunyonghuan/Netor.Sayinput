using Netor.Sayinput.Desktop.Controls;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 扫光循环的无缝性。用户报告「背景动画播放完成后继续循环时被切断、闪动」，
/// 根因是位移只在玻璃内部从 −62% 走到 +62%：整圈最亮的时刻恰好是复位的那一刻。
/// <para>
/// 这些断言守的是几何前提，不是实现细节：只要光斑在相位 0 与相位 1 都完整落在玻璃外，
/// 接缝两帧画出来的玻璃就是同一张图，循环在视觉上必然连续。反过来说，
/// 任何让光斑在周期两端仍与玻璃相交的改动都会让这些测试失败。
/// </para>
/// </summary>
[TestClass]
public sealed class PanelSheenTests
{
    /// <summary>面板常见尺寸：空玻璃、单行、到上限换行后的多行。</summary>
    private static readonly (double Width, double Height)[] Sizes =
    [
        (56, 38),
        (120, 38),
        (320, 38),
        (320, 120),
    ];

    [TestMethod]
    public void 循环起点光斑完全在玻璃左侧之外()
    {
        foreach (var (width, height) in Sizes)
        {
            var frame = PanelSheen.Frame(width, height, 0);
            Assert.IsTrue(
                frame.Right <= 0.001,
                $"{width}×{height}：相位 0 时光斑右边界应在玻璃左边界之外，实际 {frame.Right:0.###}");
        }
    }

    [TestMethod]
    public void 循环终点光斑完全在玻璃右侧之外()
    {
        foreach (var (width, height) in Sizes)
        {
            var frame = PanelSheen.Frame(width, height, 1);
            Assert.IsTrue(
                frame.Left >= width - 0.001,
                $"{width}×{height}：相位 1 时光斑左边界应越过玻璃右边界，实际 {frame.Left:0.###}");
        }
    }

    [TestMethod]
    public void 接缝两帧的绘制结果一致()
    {
        // 相位 1 与相位 0 是同一个接缝的两侧：行程是线性插值且两端都在玻璃外，
        // 所以两帧在玻璃范围内的可见像素都只有底色，画出来等价。
        foreach (var (width, height) in Sizes)
        {
            var start = PanelSheen.Frame(width, height, 0);
            var end = PanelSheen.Frame(width, height, 1);
            // 起点贴住左边界的是光斑的右边界，终点贴住右边界的是光斑的左边界：
            // 两端都与玻璃零重叠，所以接缝两侧画出来的像素完全相同。
            Assert.AreEqual(0d, start.Right, 0.001, $"{width}×{height}：起点光斑右边界应恰好贴住左边界");
            Assert.AreEqual(width, end.Left, 0.001, $"{width}×{height}：终点光斑左边界应恰好贴住右边界");
        }
    }

    [TestMethod]
    public void 扫光全程单向移动不回头()
    {
        // 旧实现是固定 1.24×玻璃宽的行程，光斑本身比玻璃还宽，导致整圈有一半时间
        // 玻璃上同时存在两处亮带、且亮度在复位时突降。单向且单调是「看着在连续播放」的前提。
        var previous = double.NegativeInfinity;
        for (var i = 0; i <= 1000; i++)
        {
            var frame = PanelSheen.Frame(320, 38, i / 1000d);
            Assert.IsTrue(frame.CenterX > previous, "光斑中心必须单调右移");
            previous = frame.CenterX;
        }
    }

    [TestMethod]
    public void 玻璃内任何时刻最多出现一道亮带()
    {
        // 一道亮带在 x 方向的实际跨度就是光斑水平投影宽度；它必须小于玻璃宽度，
        // 否则「一条光扫过」会变成「满屏两处亮斑」，视觉上更接近闪动而不是扫过。
        foreach (var (width, height) in Sizes)
        {
            var frame = PanelSheen.Frame(width, height, 0.5);
            Assert.IsTrue(
                frame.ExtentX < width,
                $"{width}×{height}：光斑投影宽 {frame.ExtentX:0.##} 不应超过玻璃宽 {width}");
        }
    }

    [TestMethod]
    public void 光斑竖直覆盖整块玻璃()
    {
        // 倾斜后光斑若比玻璃矮，上下会露出没有光的两条边，扫过时像一条断掉的亮线。
        foreach (var (width, height) in Sizes)
        {
            var frame = PanelSheen.Frame(width, height, 0.5);
            var projectedY = frame.BandHeight * Math.Cos(frame.AngleRadians)
                + frame.BandWidth * Math.Abs(Math.Sin(frame.AngleRadians));
            Assert.IsTrue(
                projectedY >= height,
                $"{width}×{height}：光斑竖直投影 {projectedY:0.##} 应盖满玻璃高 {height}");
        }
    }

    [TestMethod]
    public void 倾角接近竖直而不是四十五度()
    {
        // 原型 100deg 的渐变轴只偏离竖直 10°，旧实现用 (0,1)→(1,0) 近似成 45°，
        // 于是光带显得又宽又斜。这里锁住倾角，避免又滑回 45°。
        // 符号也必须锁：CSS 100deg 的等宽线是「/」走向（顶端向右偏），写成负角会变成反向的「\」。
        var frame = PanelSheen.Frame(320, 38, 0.5);
        Assert.AreEqual(10d * Math.PI / 180, frame.AngleRadians, 1e-9);
    }
}
