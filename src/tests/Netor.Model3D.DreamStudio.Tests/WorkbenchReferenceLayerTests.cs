using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class WorkbenchReferenceLayerTests
{
    [TestMethod]
    public void ShowShape_ReloadRollback_TracksFingerprintOfDisplayedSource()
    {
        var mesh = ObjMeshReader.Parse(new StringReader("v 0 0 0\nv 0 1 0\nv 0.2 0.7 0\nvn 0 0 1\nf 1//1 2//1 3//1"), "standing");
        var actor = new Character("mesh", "预览", []);
        var edited = actor.Resize("height", 1.01);
        using var layer = new WorkbenchReferenceLayer(new Scene());
        string a = new('A', 64), b = new('B', 64);
        layer.Show(mesh, actor, a);
        layer.ShowShape(edited);
        Assert.AreEqual(a, layer.SourceSha256);
        layer.Show(mesh, actor, b);
        Assert.AreEqual(b, layer.SourceSha256);
        Assert.IsTrue(layer.Rollback(layer.Current!));
        Assert.AreSame(edited, layer.CurrentShape);
        Assert.AreEqual(a, layer.SourceSha256);
    }

    private static ReferenceMesh Triangle() => ObjMeshReader.Parse(new StringReader("""
        v 0 2 0
        v 6 2 0
        v 0 3 0
        v 0 -1 0
        vn 0 0 1
        f 1//1 2//1 3//1
        """), "sample.obj");

    [TestMethod]
    public void Show_WideMeshWithUnusedVertex_GroundsOnlyDrawnCorners()
    {
        var mesh = Triangle();
        var scene = new Scene();
        using var layer = new WorkbenchReferenceLayer(scene);
        layer.Show(mesh);
        var surface = layer.Current!;
        var points = surface.Geometry.GetAttribute(BufferGeometry.Position)!;
        Assert.AreEqual(0f, points.GetVector3(0).Y + surface.Position.Y, 1e-5f);
        Assert.AreEqual(5.6f / 6, points.GetVector3(2).Y + surface.Position.Y, 1e-5f);
        Assert.AreEqual(new Vector3(0, 2, 0), mesh.Positions[0]);
        Assert.AreEqual(new Vector3(0, -1, 0), mesh.Positions[3]);
        Assert.AreSame(surface, scene.Find("workbench.reference"));
    }

    [TestMethod]
    public void Rollback_DelayedError_OnlyRestoresPreviousForCurrentSurface()
    {
        var scene = new Scene();
        using var layer = new WorkbenchReferenceLayer(scene);
        layer.Show(Triangle());
        var first = layer.Current!;
        layer.Show(Triangle());
        var second = layer.Current!;
        Assert.AreNotSame(first, second);
        Assert.AreSame(second, scene.Find("workbench.reference"));
        Assert.IsFalse(layer.Rollback(first));
        Assert.IsTrue(layer.Rollback(second));
        Assert.AreSame(first, layer.Current);
        Assert.AreSame(first, scene.Find("workbench.reference"));
        Assert.IsFalse(layer.Rollback(second));
    }

    [TestMethod]
    public void ShowShape_ReadOnlyOrNonStandingInput_DoesNotModifyScene()
    {
        using var layer = new WorkbenchReferenceLayer(new Scene());
        layer.Show(Triangle());
        var readOnly = layer.Current;
        var actor = new Character("mesh", "站姿", []);
        Assert.ThrowsExactly<InvalidOperationException>(() => layer.ShowShape(actor));
        Assert.ThrowsExactly<InvalidDataException>(() => layer.Show(Triangle(), actor));
        Assert.AreSame(readOnly, layer.Current);
        Assert.IsNull(layer.CurrentShape);
    }

    [TestMethod]
    public void Show_InvalidCandidate_PreservesCurrentSurface()
    {
        using var layer = new WorkbenchReferenceLayer(new Scene());
        layer.Show(Triangle());
        var first = layer.Current!;
        var bad = new ReferenceMesh("bad.obj", [], [], [], default);
        Assert.ThrowsExactly<InvalidDataException>(() => layer.Show(bad));
        Assert.AreSame(first, layer.Current);
    }

    [TestMethod]
    public void Dispose_PendingError_RemovesSurfaceAndIgnoresLateRollback()
    {
        var scene = new Scene();
        var layer = new WorkbenchReferenceLayer(scene);
        layer.Show(Triangle());
        var first = layer.Current!;
        Assert.IsTrue(layer.Rollback(first));
        Assert.IsNull(layer.Current);
        layer.Show(Triangle());
        var last = layer.Current!;
        layer.Dispose();
        Assert.IsNull(scene.Find("workbench.reference"));
        Assert.IsFalse(layer.Rollback(last));
        Assert.ThrowsExactly<ObjectDisposedException>(() => layer.Show(Triangle()));
    }
}
