using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 面板定位：玻璃水平居中于胶囊圆心，底边落在圆心上方「胶囊半宽 + 20」。
/// 回归背景：面板曾经以自身中心对齐胶囊中心，于是玻璃盖住胶囊；
/// 原型的做法是向上生长，胶囊始终露在面板下方，用户能继续看到状态环。
/// </summary>
[TestClass]
public sealed class PanelGeometryTests
{
    private static readonly PixelSpan Area = new(0, 0, 2000, 1200);

    [TestMethod]
    public void Place_玻璃水平居中于圆心()
    {
        // 窗口 356 宽，左右各 18 留白，玻璃 320 宽；圆心在 1000。
        var place = PanelGeometry.Place(Area, 1000, 1100, 40, 356, 200, 18, 18, 26);

        // 玻璃中心 = X + 18 + 320/2 应等于 1000。
        Assert.AreEqual(1000 - 18 - 160, place.X);
        Assert.IsFalse(place.ClampedLeft);
        Assert.IsFalse(place.ClampedRight);
    }

    [TestMethod]
    public void Place_玻璃底边落在圆心上方gap处()
    {
        // 窗口高 200，下留白 26，圆心 1100，gap 40：
        // 玻璃底边 = Y + (200 - 26) 应等于 1100 - 40 = 1060 → Y = 886。
        var place = PanelGeometry.Place(Area, 1000, 1100, 40, 356, 200, 18, 18, 26);

        Assert.AreEqual(886, place.Y);
    }

    [TestMethod]
    public void Place_玻璃不出工作区上缘()
    {
        // 圆心很靠上时玻璃会被顶到工作区外，必须夹住。
        var place = PanelGeometry.Place(Area, 1000, 80, 40, 356, 200, 18, 18, 26);

        Assert.AreEqual(0, place.Y);
    }

    [TestMethod]
    public void Place_玻璃不出工作区左右缘()
    {
        var left = PanelGeometry.Place(Area, 100, 1100, 40, 356, 200, 18, 18, 26);
        var right = PanelGeometry.Place(Area, 1950, 1100, 40, 356, 200, 18, 18, 26);

        Assert.AreEqual(0, left.X);
        Assert.IsTrue(left.ClampedLeft);
        Assert.AreEqual(2000 - 356, right.X);
        Assert.IsTrue(right.ClampedRight);
    }

    [TestMethod]
    public void Gap_随胶囊尺寸联动()
    {
        // 原型 box/2 + 20：基准 36 的胶囊对应 38，放到 42 时是 41。
        Assert.AreEqual(38, PanelGeometry.Gap(CapsuleMetrics.For(36)));
        Assert.AreEqual(41, PanelGeometry.Gap(CapsuleMetrics.For(42)));
        Assert.AreEqual(36, PanelGeometry.Gap(CapsuleMetrics.For(32)));
        Assert.AreEqual(68, PanelGeometry.Gap(CapsuleMetrics.For(96)));
    }

    [TestMethod]
    public void Gap_胶囊越大间距越大()
    {
        var small = PanelGeometry.Gap(CapsuleMetrics.For(32));
        var large = PanelGeometry.Gap(CapsuleMetrics.For(96));

        Assert.IsTrue(large > small, "胶囊放大后间距必须跟着长，否则面板会压在环上");
    }

    [TestMethod]
    public void WindowSize_等于玻璃加四周留白()
    {
        var (width, height) = PanelGeometry.WindowSize(320, 103);

        Assert.AreEqual(320 + PanelGeometry.InsetLeft + PanelGeometry.InsetRight, width);
        Assert.AreEqual(103 + PanelGeometry.InsetTop + PanelGeometry.InsetBottom, height);
    }
}
