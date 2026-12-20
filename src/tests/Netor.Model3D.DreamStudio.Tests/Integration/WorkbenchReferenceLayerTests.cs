using System.Numerics;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests.Integration;

// 只接受显式提供的本地 02 基准文件。测试工程不内置、不复制用户资产。
[TestClass]
[TestCategory("Integration")]
public sealed class WorkbenchReferenceLayerTests
{
    private const string ExpectedHash = "C4C6A72C66943D5819D43E483E7595FD7461C0173EDBD60720CDDD22E7D73BC7";

    private static string Fingerprint(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    [TestMethod]
    [DataRow("height", 1, 0)]
    [DataRow("shoulderWidth", 0, 795)]
    [DataRow("chestWidth", 0, 745)]
    [DataRow("chestDepth", 2, 745)]
    [DataRow("waistWidth", 0, 655)]
    [DataRow("waistDepth", 2, 655)]
    [DataRow("hipWidth", 0, 520)]
    [DataRow("hipDepth", 2, 520)]
    public void ShowShape_StandingObj_ChangesRenderedSpanAndRestoresBuffers(string key, int axis, int level)
    {
        string? path = Environment.GetEnvironmentVariable("DREAMSTUDIO_M9_OBJ");
        if (string.IsNullOrWhiteSpace(path))
        {
            Assert.Inconclusive("未指定 DREAMSTUDIO_M9_OBJ；本机站姿集成用例未执行。");
            return;
        }
        var mesh = ObjMeshReader.Read(path);
        Assert.AreEqual(ExpectedHash, Fingerprint(path), "必须使用指定的 02-Hairless 基准，不能用其他模型代替。");
        Assert.AreEqual(14721, mesh.Triangles.Count);
        Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
        var neutral = new Character("mesh", "参考模型", []);
        var editor = new StudioSession(new StudioPackage(PackageRules.CurrentSchemaVersion,
            PackageRules.CurrentRig, neutral, [], [], []));
        using var layer = new WorkbenchReferenceLayer(new Scene());
        layer.Show(mesh, neutral);
        var original = Capture(layer, neutral);
        // 取同一组初始角点，避免把移动的手臂或切片范围变化误计为目标躯干变化。
        int[] slice = Enumerable.Range(0, original.Points.Length).Where(i =>
        {
            var p = original.Points[i] / CharacterRig.BaseHeight;
            if (axis == 1) return true;
            float halfWidth = level switch { 795 => .11f, 520 => .11f, _ => .063f };
            return Math.Abs(p.Y - level / 1000f) < .012f && Math.Abs(p.X) <= halfWidth;
        }).ToArray();
        Assert.IsTrue(slice.Length > 2, $"{key} 截面无足够采样点");
        float Span(Vector3[] points) => slice.Max(i => points[i][axis]) - slice.Min(i => points[i][axis]);
        float baseline = Span(original.Points);
        foreach (double value in new[] { spec.Min, spec.Max })
        {
            editor.EditActor(neutral.Resize(key, value), key);
            editor.EndGesture();
            layer.ShowShape(editor.Actor);
            var changed = Capture(layer, editor.Actor);
            float delta = Span(changed.Points) - baseline;
            Assert.IsTrue(Math.Sign(value - spec.Default) * delta > .001f, $"{key}={value} 截面变化异常：{delta}");
            editor.Undo();
            layer.ShowShape(editor.Actor);
            Same(original, Capture(layer, editor.Actor));
            editor.Redo();
            layer.ShowShape(editor.Actor);
            Same(changed, Capture(layer, editor.Actor));
            layer.Show(ObjMeshReader.Read(path), editor.Actor);
            Same(changed, Capture(layer, editor.Actor));
            editor.EditActor(BodyCatalog.Reset(editor.Actor, spec.Group));
            layer.ShowShape(editor.Actor);
            Same(original, Capture(layer, editor.Actor));
        }
        Assert.AreEqual(ExpectedHash, Fingerprint(path));
    }

    private static (Vector3[] Points, Vector3[] Normals) Capture(WorkbenchReferenceLayer layer, Character actor)
    {
        var surface = layer.Current!;
        Assert.AreSame(actor, layer.CurrentShape);
        var positions = surface.Geometry.GetAttribute(BufferGeometry.Position)!;
        var normals = surface.Geometry.GetAttribute(BufferGeometry.Normal)!;
        Assert.AreEqual(14721 * 3, positions.Count);
        Assert.AreEqual(positions.Count, normals.Count);
        var points = new Vector3[positions.Count];
        var directions = new Vector3[positions.Count];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = positions.GetVector3(i) + surface.Position;
            directions[i] = normals.GetVector3(i);
        }
        Assert.IsTrue(points.All(p => float.IsFinite(p.LengthSquared())));
        Assert.IsTrue(directions.All(n => MathF.Abs(n.LengthSquared() - 1) < .0001f));
        Assert.AreEqual(0f, points.Min(p => p.Y), .00001f);
        Assert.AreEqual(CharacterRig.BaseHeight * actor.Size("height"), points.Max(p => p.Y), .00001f);
        return (points, directions);
    }

    private static void Same((Vector3[] Points, Vector3[] Normals) expected, (Vector3[] Points, Vector3[] Normals) actual)
    {
        CollectionAssert.AreEqual(expected.Points, actual.Points);
        CollectionAssert.AreEqual(expected.Normals, actual.Normals);
    }
}
