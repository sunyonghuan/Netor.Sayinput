using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>胶囊偏移按逻辑像素往返，吸附距离随 DPI 放大。</summary>
[TestClass]
public sealed class OverlayGeometryTests
{
    [TestMethod]
    public void Resolve_RoundTripsLogicalOffset_AtDoubleScale()
    {
        var area = new PixelSpan(0, 0, 2000, 1200);
        var point = OverlayGeometry.Resolve(area, 2, "24,24", 64, 72);
        var text = OverlayGeometry.Format(area, 2, point.X, point.Y, 64, 72);

        Assert.AreEqual("24,24", text);
        Assert.AreEqual(1824, point.X);
        Assert.AreEqual(1008, point.Y);
    }

    [TestMethod]
    public void Resolve_SnapsWhenCloserThanTwelveLogicalPixels()
    {
        var area = new PixelSpan(0, 0, 100, 100);
        var point = OverlayGeometry.Resolve(area, 1, "70,24", 20, 20);

        Assert.AreEqual(12, point.X);
    }

    [TestMethod]
    public void Default_KeepsTwentyFourLogicalMargin()
    {
        var area = new PixelSpan(0, 0, 1000, 800);
        var point = OverlayGeometry.Default(area, 1.5, 48, 64);

        Assert.AreEqual(1000 - 36 - 72, point.X);
        Assert.AreEqual(800 - 36 - 96, point.Y);
    }
}
