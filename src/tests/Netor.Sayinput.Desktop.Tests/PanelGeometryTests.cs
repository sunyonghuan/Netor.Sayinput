using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>面板默认贴在胶囊左侧；左侧不够时改贴工作区左缘。</summary>
[TestClass]
public sealed class PanelGeometryTests
{
    [TestMethod]
    public void Place_PutsPanelOnTheLeft_AndAlignsBottomWithCapsule()
    {
        var area = new PixelSpan(0, 0, 2000, 1200);
        var place = PanelGeometry.Place(area, 1800, 400, 64, 72, 520, 240, 1);

        Assert.IsFalse(place.PinnedLeft);
        Assert.AreEqual(1800 - 8 - 520, place.X);
        Assert.AreEqual(400 + 72 - 240, place.Y);
    }

    [TestMethod]
    public void Place_PinsToLeftEdge_WhenCapsuleHasNoRoom()
    {
        var area = new PixelSpan(0, 0, 2000, 1200);
        var place = PanelGeometry.Place(area, 30, 100, 64, 72, 520, 200, 1);

        Assert.IsTrue(place.PinnedLeft);
        Assert.AreEqual(12, place.X);
        Assert.AreEqual(12, place.Y);
    }
}
