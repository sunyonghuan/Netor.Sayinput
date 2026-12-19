using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class WorkbenchCameraTests
{
    [TestMethod]
    [DataRow(1152, 800, 364)]
    [DataRow(660, 510, 364)]
    [DataRow(660, 980, 364)]
    [DataRow(660, 510, 0)]
    public void Frame_InitialView_KeepsHeadFeetAndHandsOutsidePanel(int width, int height, int inset)
    {
        var camera = new WorkbenchCamera();
        float crown = CharacterRig.BaseHeight * (float)PackageRules.Range("height").Max;
        Vector3[] points = [new(0, crown, 0), new(.36f, 0, .6f), new(-.36f, 0, .6f),
            new(1.84f, 4.9f, 0), new(-1.84f, 4.9f, 0)];

        camera.Frame(width, height, inset, WorkbenchCamera.InitialYaw, WorkbenchCamera.InitialPitch, 1);

        foreach (var point in points)
        {
            var ndc = camera.Project(point);
            float x = (ndc.X + 1) * width / 2;
            Assert.IsTrue(x > 0 && x < width - inset && Math.Abs(ndc.Y) < 1, $"{point} outside view: {ndc}");
        }
    }

    [TestMethod]
    public void Frame_CollapsingPanel_RecentersWithoutChangingVerticalScale()
    {
        var camera = new WorkbenchCamera();
        camera.Frame(1152, 800, 364, 0, WorkbenchCamera.InitialPitch, 1);
        var before = camera.Project(Vector3.Zero);

        camera.Frame(1152, 800, 0, 0, WorkbenchCamera.InitialPitch, 1);
        var after = camera.Project(Vector3.Zero);

        Assert.AreEqual(-364f / 1152, before.X, .0001f);
        Assert.AreEqual(0f, after.X, .0001f);
        Assert.AreEqual(before.Y, after.Y, .0001f);
    }

    [TestMethod]
    public void Frame_GroundGrid_NearerCellsAppearLowerAndWider()
    {
        var camera = new WorkbenchCamera();
        camera.Frame(1152, 800, 364, 0, WorkbenchCamera.InitialPitch, 1);

        var near = camera.Project(new Vector3(1, 0, 2));
        var far = camera.Project(new Vector3(1, 0, -2));

        Assert.IsGreaterThan(far.X, near.X);
        Assert.IsLessThan(far.Y, near.Y);
    }
}
