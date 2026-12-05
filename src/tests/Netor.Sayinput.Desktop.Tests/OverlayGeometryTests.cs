using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 胶囊落位：工作区水平居中、距底一段距离。
/// 回归背景：旧实现记「距右下角偏移」，改成居中锚点后那些上千像素的坐标会把胶囊推到屏幕最右缘，
/// 用户看到的是「居中没生效」，所以 Resolve 必须能识别旧格式并退回默认位。
/// </summary>
[TestClass]
public sealed class OverlayGeometryTests
{
    private static readonly PixelSpan Area = new(0, 0, 2000, 1200);

    [TestMethod]
    public void Default_水平居中_距底二十四()
    {
        var point = OverlayGeometry.Default(Area, 1, 56, 56);

        Assert.AreEqual(2000 / 2 - 28, point.X);
        Assert.AreEqual(1200 - 24 - 56, point.Y);
    }

    [TestMethod]
    public void Default_按DPI放大距底与尺寸()
    {
        var point = OverlayGeometry.Default(Area, 2, 56, 56);

        // 逻辑 24 → 物理 48；逻辑 56 → 物理 112。
        Assert.AreEqual(2000 / 2 - 56, point.X);
        Assert.AreEqual(1200 - 48 - 112, point.Y);
    }

    [TestMethod]
    public void CenterBottom_正偏移向右_负偏移向左()
    {
        var right = OverlayGeometry.CenterBottom(Area, 1, 56, 56, dx: 40, dy: 24);
        var left = OverlayGeometry.CenterBottom(Area, 1, 56, 56, dx: -40, dy: 24);

        Assert.AreEqual(2000 / 2 - 28 + 40, right.X);
        Assert.AreEqual(2000 / 2 - 28 - 40, left.X);
        Assert.AreEqual(right.Y, left.Y);
    }

    [TestMethod]
    public void Resolve_往返保持偏移()
    {
        var point = OverlayGeometry.Resolve(Area, 1, "30,48", 56, 56);
        var text = OverlayGeometry.Format(Area, 1, point.X, point.Y, 56, 56);

        Assert.AreEqual("30,48", text);
    }

    [TestMethod]
    public void Resolve_旧右下角坐标退回默认位()
    {
        // 旧格式在 2000 宽的工作区里常是四位数：新语义下水平偏移不可能超过半宽。
        var point = OverlayGeometry.Resolve(Area, 1, "1327,77", 56, 56);
        var fallback = OverlayGeometry.Default(Area, 1, 56, 56);

        Assert.AreEqual(fallback.X, point.X);
        Assert.AreEqual(fallback.Y, point.Y);
    }

    [TestMethod]
    public void Resolve_空偏移退回默认位()
    {
        var point = OverlayGeometry.Resolve(Area, 1, null, 56, 56);
        var fallback = OverlayGeometry.Default(Area, 1, 56, 56);

        Assert.AreEqual(fallback.X, point.X);
        Assert.AreEqual(fallback.Y, point.Y);
    }

    [TestMethod]
    public void Resolve_负距底视为非法()
    {
        var point = OverlayGeometry.Resolve(Area, 1, "0,-10", 56, 56);
        var fallback = OverlayGeometry.Default(Area, 1, 56, 56);

        Assert.AreEqual(fallback.Y, point.Y);
    }

    [TestMethod]
    public void CenterBottom_被夹进工作区()
    {
        var small = new PixelSpan(0, 0, 200, 200);
        var point = OverlayGeometry.CenterBottom(small, 1, 56, 56, dx: 500, dy: 24);

        Assert.AreEqual(200 - 56, point.X);
        Assert.IsTrue(point.Y >= 0);
    }
}
