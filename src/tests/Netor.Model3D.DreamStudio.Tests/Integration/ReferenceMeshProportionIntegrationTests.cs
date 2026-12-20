using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests.Integration;

[TestClass]
[TestCategory("Integration")]
public sealed class ReferenceMeshProportionIntegrationTests
{
    private const string Hash = "C4C6A72C66943D5819D43E483E7595FD7461C0173EDBD60720CDDD22E7D73BC7";
    private const float Height = CharacterRig.BaseHeight;
    private const float Tolerance = .01f / CharacterRig.CentimetersPerUnit;
    private static Character Neutral => new("preview", "standing", []);

    private static ReferenceMesh ReadStanding()
    {
        string? path = Environment.GetEnvironmentVariable("DREAMSTUDIO_M9_OBJ");
        if (string.IsNullOrWhiteSpace(path)) Assert.Inconclusive("需要显式提供 DREAMSTUDIO_M9_OBJ 的 02 站姿副本。");
        var (mesh, hash) = ObjMeshReader.ReadWithHash(path!, CancellationToken.None);
        Assert.AreEqual(Hash, hash, "需要指定的 02-Hairless 基准文件。");
        return mesh;
    }

    [TestMethod]
    [DataRow("headScale", 1, 855, 1000)]
    [DataRow("headWidth", 0, 930, 0)]
    [DataRow("neckLength", 1, 805, 855)]
    [DataRow("torsoLength", 1, 520, 805)]
    [DataRow("thighLength", 1, 300, 520)]
    [DataRow("calfLength", 1, 80, 300)]
    [DataRow("legSpacing", 0, 300, 0)]
    [DataRow("thighWidth", 0, 395, 0)]
    [DataRow("calfWidth", 0, 210, 0)]
    [DataRow("footLength", 2, 20, 0)]
    [DataRow("footWidth", 0, 10, 0)]
    public void ShowShape_StandingLimits_ChangeOriginalSectionAndRestoreCorners(string key, int axis, int level, int end)
    {
        var mesh = ReadStanding();
        Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
        var session = new StudioSession(new StudioPackage(PackageRules.CurrentSchemaVersion,
            PackageRules.CurrentRig, Neutral, [], [], []));
        using var layer = new WorkbenchReferenceLayer(new Scene());
        layer.Show(mesh, session.Actor);
        var baseline = Capture(layer, session.Actor);
        int[] slice = Slice(baseline.Points, level, key);
        int[] top = axis == 1 ? Slice(baseline.Points, end, key) : [];
        float Measure(Vector3[] points) => axis == 1
            ? top.Average(i => points[i].Y) - slice.Average(i => points[i].Y)
            : slice.Max(i => points[i][axis]) - slice.Min(i => points[i][axis]);

        foreach (double value in new[] { spec.Min, spec.Max })
        {
            session.EditActor(Neutral.Resize(key, value), key);
            session.EndGesture();
            layer.ShowShape(session.Actor);
            var changed = Capture(layer, session.Actor);
            float delta = Measure(changed.Points) - Measure(baseline.Points);
            Assert.IsTrue(delta * Math.Sign(value - spec.Default) > .001f, $"{key}={value}: {delta}");
            if (key == "torsoLength") CheckArms(baseline.Points, changed.Points, value);

            session.Undo();
            layer.ShowShape(session.Actor);
            Same(baseline, Capture(layer, session.Actor));
            session.Redo();
            layer.ShowShape(session.Actor);
            Same(changed, Capture(layer, session.Actor));
            layer.Show(ReadStanding(), session.Actor);
            Same(changed, Capture(layer, session.Actor));
            session.EditActor(BodyCatalog.Reset(session.Actor, spec.Group));
            layer.ShowShape(session.Actor);
            Same(baseline, Capture(layer, session.Actor));
        }
    }

    // 固定基准角点索引。单腿和足宽不计入腿距；髋线上剔除手掌，肩线只取颈根附近。
    private static int[] Slice(Vector3[] points, int level, string key)
    {
        int[] slice = Enumerable.Range(0, points.Length).Where(i =>
        {
            var p = points[i] / Height;
            if (key == "footLength") return p.Y < .044f && p.X > 0;
            if (MathF.Abs(p.Y - level * .001f) > .011f) return false;
            return key switch
            {
                "footWidth" or "calfWidth" or "thighWidth" => p.X > 0,
                _ when level == 520 => MathF.Abs(p.X) < .075f,
                _ when level == 805 => MathF.Abs(p.X) < .05f,
                _ => true
            };
        }).ToArray();
        Assert.IsTrue(slice.Length > 2, $"{key}: missing slice at {level}");
        return slice;
    }

    private static void CheckArms(Vector3[] original, Vector3[] changed, double value)
    {
        // 用未受躯干参数影响的头宽抵消全身归一倍率。手掌到肩端应近似刚性，不能随胸腹一起变长。
        var head = Slice(original, 930, "headWidth");
        float HeadWidth(Vector3[] points) => head.Max(i => points[i].X) - head.Min(i => points[i].X);
        float scale = HeadWidth(changed) / HeadWidth(original);
        foreach (int side in new[] { -1, 1 })
        {
            int[] hands = Enumerable.Range(0, original.Length).Where(i =>
                original[i].X * side > .15f * Height && original[i].Y < .52f * Height).ToArray();
            int[] shoulders = Enumerable.Range(0, original.Length).Where(i =>
                original[i].X * side > .05f * Height && Math.Abs(original[i].Y / Height - .81f) < .005f).ToArray();
            Assert.IsTrue(hands.Length > 2 && shoulders.Length > 2);
            float Length(Vector3[] points) => shoulders.Average(i => points[i].Y) - hands.Average(i => points[i].Y);
            Assert.AreEqual(Length(original) * scale, Length(changed), .005f, $"side={side}, torsoLength={value}");
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public void ShowShape_NineteenKeysAtLimits_PreserveAnchorsAndGroupReset(bool large, bool wide)
    {
        var mesh = ReadStanding();
        var actor = ReferenceMeshProportionTests.Combined(large, wide);
        using var layer = new WorkbenchReferenceLayer(new Scene());
        var neutral = Neutral;
        layer.Show(mesh, neutral);
        var baseline = Capture(layer, neutral);

        layer.ShowShape(actor);
        var changed = Capture(layer, actor);
        Assert.IsFalse(baseline.Points.SequenceEqual(changed.Points));
        Assert.IsFalse(baseline.Normals.SequenceEqual(changed.Normals));
        int floor = Array.IndexOf(baseline.Points, baseline.Points.MinBy(p => p.Y));
        int crown = Array.IndexOf(baseline.Points, baseline.Points.MaxBy(p => p.Y));
        Assert.AreEqual(0f, changed.Points[floor].Y, Tolerance);
        Assert.AreEqual(Height * actor.Size("height"), changed.Points[crown].Y, Tolerance);
        foreach (var group in ReferenceMeshProportionTests.BodySpecs.Select(s => s.Group).Distinct())
        {
            actor = BodyCatalog.Reset(actor, group);
            layer.ShowShape(actor);
            _ = Capture(layer, actor);
        }
        Same(baseline, Capture(layer, actor));
    }

    private static (Vector3[] Points, Vector3[] Normals) Capture(WorkbenchReferenceLayer layer, Character actor)
    {
        Assert.AreSame(actor, layer.CurrentShape);
        var surface = layer.Current!;
        var positions = surface.Geometry.GetAttribute(BufferGeometry.Position)!;
        var normals = surface.Geometry.GetAttribute(BufferGeometry.Normal)!;
        Assert.AreEqual(14721 * 3, positions.Count);
        Assert.AreEqual(positions.Count, normals.Count);
        var points = new Vector3[positions.Count];
        var directions = new Vector3[normals.Count];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = positions.GetVector3(i) + surface.Position;
            directions[i] = normals.GetVector3(i);
        }
        Assert.IsTrue(points.All(p => float.IsFinite(p.LengthSquared())));
        Assert.IsTrue(directions.All(n => MathF.Abs(n.LengthSquared() - 1) < .0001f));
        Assert.AreEqual(0f, points.Min(p => p.Y), Tolerance);
        Assert.AreEqual(Height * actor.Size("height"), points.Max(p => p.Y), Tolerance);
        return (points, directions);
    }

    private static void Same((Vector3[] Points, Vector3[] Normals) expected, (Vector3[] Points, Vector3[] Normals) actual)
    {
        CollectionAssert.AreEqual(expected.Points, actual.Points);
        CollectionAssert.AreEqual(expected.Normals, actual.Normals);
    }
}
