using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>玻璃卡片以胶囊中心为锚点，阴影外框限制在工作区。</summary>
[TestClass]
public sealed class PanelGeometryTests
{
    [TestMethod]
    public void Place_AlignsCardCenter_WithCapsuleCenter()
    {
        var area = new PixelSpan(0, 0, 2000, 1200);
        var place = PanelGeometry.Place(area, 1200, 400, 64, 72, 520, 240, 1);

        Assert.IsFalse(place.PinnedLeft);
        Assert.AreEqual(1200 + (64 - 520) / 2, place.X);
        Assert.AreEqual(400 + (72 - 240) / 2 + (32 - 18) / 2, place.Y);
    }

    [TestMethod]
    public void Place_PinsToLeftEdge_AndClampsToWorkingArea_WhenCapsuleHasNoRoom()
    {
        var area = new PixelSpan(0, 0, 2000, 1200);
        var place = PanelGeometry.Place(area, 30, 10, 64, 72, 520, 200, 1);

        Assert.IsTrue(place.PinnedLeft);
        Assert.AreEqual(0, place.X);
        Assert.AreEqual(0, place.Y);
    }
}
