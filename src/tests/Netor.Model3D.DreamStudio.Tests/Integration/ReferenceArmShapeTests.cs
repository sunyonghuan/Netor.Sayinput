using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests.Integration;

[TestClass]
[TestCategory("Integration")]
public sealed class ReferenceArmShapeTests
{
    [TestMethod]
    [DataRow("upperArmLength", .49f, .14f)]
    [DataRow("forearmLength", .49f, .14f)]
    [DataRow("fingerLength", .477f, .14f)]
    [DataRow("palmWidth", .495f, .14f)]
    [DataRow("upperArmWidth", .707f, .068f)]
    [DataRow("forearmWidth", .61f, .093f)]
    public void Apply_ArmExtremes_MoveBothSidesAndPreserveHeadAndLegs(string key, float y, float x)
    {
        var mesh = Read();
        var actor = new Character("shape", "站姿", []);
        using var initial = new ReferenceMeshGeometry(mesh, false, actor);
        Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
        foreach (var value in new[] { spec.Min, spec.Max })
        {
            using var changed = new ReferenceMeshGeometry(mesh, false, actor.Resize(key, value));
            foreach (int side in new[] { -1, 1 })
            {
                int[] ids = Enumerable.Range(1, mesh.Positions.Count).Where(id =>
                {
                    var p = initial.Point(id) / CharacterRig.BaseHeight;
                    return MathF.Abs(p.Y + .5f - y) < .012f && p.X * side > x;
                }).ToArray();
                Assert.IsTrue(ids.Length > 2);
                float Span(ReferenceMeshGeometry g) => key.EndsWith("Length", StringComparison.Ordinal)
                    ? -ids.Average(i => g.Point(i).Y)
                    : ids.Max(i => g.Point(i).Z) - ids.Min(i => g.Point(i).Z);
                float delta = Span(changed) - Span(initial);
                Assert.IsTrue(delta * Math.Sign(value - 1) > .0001f, $"{key}, {side}, {value}, {delta}");
            }
            Check(initial, changed);
        }
    }

    [TestMethod]
    public void Apply_CombinedArmLimits_PreserveOtherRegionsAndNormals()
    {
        var mesh = Read();
        var actor = new Character("shape", "站姿", []);
        using var initial = new ReferenceMeshGeometry(mesh, false, actor);
        foreach (bool wide in new[] { false, true })
        foreach (bool longArms in new[] { false, true })
        {
            var next = actor;
            foreach (var spec in BodyCatalog.All.Where(s => ReferenceArmShape.Supports(s.Key)))
            {
                bool high = spec.Key.EndsWith("Length", StringComparison.Ordinal) ? longArms : wide;
                next = next.Resize(spec.Key, high ? spec.Max : spec.Min);
            }
            using var changed = new ReferenceMeshGeometry(mesh, false, next);
            Check(initial, changed);
            using var reset = new ReferenceMeshGeometry(mesh, false, BodyCatalog.Reset(next, BodyGroup.Arms));
            CollectionAssert.AreEqual(initial.Surface.GetAttribute(BufferGeometry.Position)!.FloatData,
                reset.Surface.GetAttribute(BufferGeometry.Position)!.FloatData);
        }
    }

    private static ReferenceMesh Read()
    {
        var path = Environment.GetEnvironmentVariable("DREAMSTUDIO_M9_OBJ");
        if (string.IsNullOrWhiteSpace(path)) Assert.Inconclusive("请显式指定 02-Hairless 模型。");
        var (mesh, sha) = ObjMeshReader.ReadWithHash(path, CancellationToken.None);
        Assert.AreEqual("C4C6A72C66943D5819D43E483E7595FD7461C0173EDBD60720CDDD22E7D73BC7", sha);
        return mesh;
    }

    private static void Check(ReferenceMeshGeometry initial, ReferenceMeshGeometry changed)
    {
        var normals = changed.Surface.GetAttribute(BufferGeometry.Normal)!;
        var source = initial.Surface.GetAttribute(BufferGeometry.Position)!;
        var points = changed.Surface.GetAttribute(BufferGeometry.Position)!;
        for (int i = 0; i < points.Count; i++)
        {
            var p = source.GetVector3(i);
            var q = points.GetVector3(i);
            float level = p.Y / CharacterRig.BaseHeight + .5f;
            if ((level is < .46f or > .82f || MathF.Abs(p.X) < .04f * CharacterRig.BaseHeight) && p != q)
                Assert.Fail($"非手臂区域移动：{p} => {q}");
            if (!(MathF.Abs(normals.GetVector3(i).LengthSquared() - 1) < .0001f)) Assert.Fail("法线异常");
        }
        Assert.AreEqual(initial.GroundOffset, changed.GroundOffset);
    }
}
