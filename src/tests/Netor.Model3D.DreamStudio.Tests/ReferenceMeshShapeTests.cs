using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class ReferenceMeshShapeTests
{
    private static Character Neutral => new("preview", "站姿", []);
    private static ReferenceMesh Standing() => ObjMeshReader.Parse(new StringReader("""
        v 0 0 0
        v 0 1 0
        v .04 .655 .03
        v -.04 .655 -.03
        v .14 .655 0
        v -.14 .655 0
        v .04 .52 .03
        v .04 .745 .03
        v .08 .795 0
        v 0 -10 0
        vn 1 0 1
        vn 0 1 0
        f 1//1 2//1 3//1
        f 1//1 4//1 5//1
        f 6//1 7//1 8//1
        f 3//2 8//2 9//2
        """), "standing.obj");

    [TestMethod]
    [DataRow("height", 2, 1)]
    [DataRow("shoulderWidth", 9, 0)]
    [DataRow("chestWidth", 8, 0)]
    [DataRow("chestDepth", 8, 2)]
    [DataRow("waistWidth", 3, 0)]
    [DataRow("waistDepth", 3, 2)]
    [DataRow("hipWidth", 7, 0)]
    [DataRow("hipDepth", 7, 2)]
    public void Shape_CatalogExtremes_MoveTargetAndKeepFloor(string key, int id, int axis)
    {
        var mesh = Standing();
        Assert.IsTrue(ReferenceMeshShape.Supports(key));
        Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
        using var start = new ReferenceMeshGeometry(mesh, false, Neutral);
        using var low = new ReferenceMeshGeometry(mesh, false, Neutral.Resize(key, spec.Min));
        using var high = new ReferenceMeshGeometry(mesh, false, Neutral.Resize(key, spec.Max));
        Assert.IsTrue(low.Point(id)[axis] < start.Point(id)[axis]);
        Assert.IsTrue(high.Point(id)[axis] > start.Point(id)[axis]);
        foreach (var sample in new[] { start, low, high })
        {
            Assert.AreEqual(0f, sample.Point(1).Y + sample.GroundOffset, 1e-5f);
            float expected = CharacterRig.BaseHeight * sample.Shape!.Size("height");
            Assert.AreEqual(expected, sample.Point(2).Y + sample.GroundOffset, 1e-5f);
        }
        Assert.AreEqual(new Vector3(0, -10, 0), mesh.Positions[9]);
    }

    [TestMethod]
    public void Shape_CombinedWaistChanges_PreserveArmsAndCornerNormals()
    {
        var mesh = Standing();
        using var start = new ReferenceMeshGeometry(mesh, false, Neutral);
        using var changed = new ReferenceMeshGeometry(mesh, false,
            Neutral.Resize("waistWidth", 1.15).Resize("waistDepth", .9));
        Assert.AreEqual(start.Point(5), changed.Point(5));
        Assert.AreEqual(start.Point(6), changed.Point(6));
        Assert.AreEqual(-changed.Point(3).X, changed.Point(4).X, 1e-5f);
        Assert.AreEqual(start.Point(3).X * 1.15f, changed.Point(3).X, 1e-5f);
        Assert.AreEqual(start.Point(3).Z * .9f, changed.Point(3).Z, 1e-5f);
        var normals = changed.Surface.GetAttribute(BufferGeometry.Normal)!;
        var n = normals.GetVector3(2);
        Assert.AreEqual(1f, n.Length(), 1e-5f);
        Assert.AreEqual(0f, Vector3.Dot(n, new Vector3(1.15f, 0, -.9f)), .001f);
        Assert.AreEqual(Vector3.UnitY, normals.GetVector3(9));
    }

    [TestMethod]
    public void Shape_DragUndoRedoAndReset_AlwaysUseOriginalVertices()
    {
        var session = new StudioSession(new StudioPackage(PackageRules.CurrentSchemaVersion,
            PackageRules.CurrentRig, Neutral, [], [], []));
        using var layer = new WorkbenchReferenceLayer(new Scene());
        layer.Show(Standing(), session.Actor);
        float[] Points() => layer.Current!.Geometry.GetAttribute(BufferGeometry.Position)!.FloatData.ToArray();
        var original = Points();
        foreach (double value in new[] { .9, 1.09, 1.15 })
        {
            session.EditActor(session.Actor.Resize("waistWidth", value), "waistWidth");
            layer.ShowShape(session.Actor);
        }
        var adjusted = Points();
        Assert.IsFalse(original.SequenceEqual(adjusted));
        session.EndGesture();
        session.Undo();
        layer.ShowShape(session.Actor);
        CollectionAssert.AreEqual(original, Points());
        Assert.IsFalse(session.CanUndo);
        session.Redo();
        layer.ShowShape(session.Actor);
        CollectionAssert.AreEqual(adjusted, Points());
        layer.ShowShape(BodyCatalog.Reset(session.Actor, BodyGroup.Trunk));
        CollectionAssert.AreEqual(original, Points());
        Assert.IsTrue(layer.Rollback(layer.Current!));
        Assert.AreSame(session.Actor, layer.CurrentShape);
        CollectionAssert.AreEqual(adjusted, Points());
    }

    [TestMethod]
    public void Shape_ResetGroup_PreservesHeightAndClearsTrunk()
    {
        var actor = Neutral.Resize("height", 1.05).Resize("hipWidth", 1.1).Resize("chestDepth", .9);
        var reset = BodyCatalog.Reset(actor, BodyGroup.Trunk);
        using var expected = new ReferenceMeshGeometry(Standing(), false, Neutral.Resize("height", 1.05));
        using var actual = new ReferenceMeshGeometry(Standing(), false, reset);
        foreach (var name in new[] { BufferGeometry.Position, BufferGeometry.Normal })
            CollectionAssert.AreEqual(expected.Surface.GetAttribute(name)!.FloatData,
                actual.Surface.GetAttribute(name)!.FloatData);
    }

    [TestMethod]
    public void Shape_InvalidOrUnsupportedKey_LeavesLastValidMeshIntact()
    {
        using var layer = new WorkbenchReferenceLayer(new Scene());
        layer.Show(Standing(), Neutral);
        var previous = layer.Current;
        Assert.ThrowsExactly<InvalidDataException>(() => layer.ShowShape(Neutral.Resize("waistWidth", double.NaN)));
        Assert.ThrowsExactly<InvalidDataException>(() => layer.ShowShape(Neutral.Resize("height", 2)));
        Assert.ThrowsExactly<InvalidDataException>(() => layer.ShowShape(Neutral.Resize("irisSize", 1.1)));
        Assert.AreSame(previous, layer.Current);
    }
}
