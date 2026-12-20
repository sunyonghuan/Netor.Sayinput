using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class ReferenceMeshProportionTests
{
    private const float Height = CharacterRig.BaseHeight;
    private const float Tolerance = .01f / CharacterRig.CentimetersPerUnit;
    private static Character Neutral => new("preview", "standing", []);
    private static Vector3 Point(float x, float y, float z = 0) => new Vector3(x, y - .5f, z) * Height;

    internal static IEnumerable<BodySpec> BodySpecs => BodyCatalog.All.Where(s =>
        ReferenceMeshShape.Supports(s.Key) && !ReferenceFaceShape.Supports(s.Key) &&
        !ReferenceArmShape.Supports(s.Key) && !ReferenceAppearance.Supports(s.Key));

    [TestMethod]
    public void Supports_StandingPose_AcceptsNineteenBodyKeysAndRejectsVirtualLength()
    {
        string[] expected = ["height", "shoulderWidth", "chestWidth", "chestDepth", "waistWidth", "waistDepth",
            "hipWidth", "hipDepth", "headScale", "headWidth", "neckLength", "torsoLength", "thighLength",
            "calfLength", "legSpacing", "thighWidth", "calfWidth", "footLength", "footWidth"];
        var keys = BodySpecs.Select(s => s.Key).ToArray();

        CollectionAssert.AreEquivalent(expected, keys);
        Assert.IsFalse(ReferenceMeshShape.Supports("legLength"));
        var invalid = Neutral with { Body = new() { ["legLength"] = 1.1 } };
        Assert.ThrowsExactly<InvalidDataException>(() => new ReferenceMeshShape(invalid, []));
        foreach (var spec in BodySpecs)
        {
            foreach (double value in new[] { Math.BitDecrement(spec.Min), Math.BitIncrement(spec.Max), double.NaN })
                Assert.ThrowsExactly<InvalidDataException>(() => new ReferenceMeshShape(Neutral.Resize(spec.Key, value), []));
        }
    }

    [TestMethod]
    [DataRow("height", 1, 0, 1)]
    [DataRow("headScale", 1, 2, 1)]
    [DataRow("headWidth", 0, 3, 4)]
    [DataRow("neckLength", 1, 5, 2)]
    [DataRow("torsoLength", 1, 6, 5)]
    [DataRow("thighLength", 1, 7, 6)]
    [DataRow("calfLength", 1, 8, 7)]
    [DataRow("legSpacing", 0, 9, 10)]
    [DataRow("thighWidth", 0, 11, 12)]
    [DataRow("calfWidth", 0, 13, 14)]
    [DataRow("footLength", 2, 15, 16)]
    [DataRow("footWidth", 0, 17, 18)]
    [DataRow("shoulderWidth", 0, 19, 20)]
    [DataRow("hipWidth", 0, 21, 22)]
    [DataRow("hipDepth", 2, 21, 22)]
    [DataRow("waistWidth", 0, 23, 24)]
    [DataRow("waistDepth", 2, 23, 24)]
    [DataRow("chestWidth", 0, 25, 26)]
    [DataRow("chestDepth", 2, 25, 26)]
    public void Shape_CatalogLimits_ResizeOnlyFromBaselineAndKeepHeight(string key, int axis, int a, int b)
    {
        Vector3[] source = [Point(.03f, 0, .07f), Point(0, 1), Point(0, .855f),
            Point(-.045f, .92f), Point(.045f, .92f), Point(.02f, .805f), Point(.04f, .52f),
            Point(.04f, .3f), Point(.032f, .08f), Point(-.04f, .3f), Point(.04f, .3f),
            Point(.013f, .385f), Point(.067f, .385f), Point(.017f, .21f), Point(.063f, .21f),
            Point(.03f, .035f, -.038f), Point(.03f, .01f, .076f), Point(.01f, .01f), Point(.05f, .01f),
            Point(-.08f, .795f), Point(.08f, .795f), Point(-.08f, .52f, -.075f), Point(.08f, .52f, .03f),
            Point(-.04f, .655f, -.025f), Point(.04f, .655f, .05f),
            Point(-.04f, .745f, -.034f), Point(.04f, .745f, .08f)];
        Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
        float Measure(Vector3[] points) => points[b][axis] - points[a][axis];

        foreach (double value in new[] { spec.Min, spec.Default, spec.Max })
        {
            var actor = Neutral.Resize(key, value);
            Vector3[] points = [.. source];
            _ = new ReferenceMeshShape(actor, points);

            if (value == spec.Default) CollectionAssert.AreEqual(source, points);
            else Assert.IsTrue((Measure(points) - Measure(source)) * Math.Sign(value - 1) > Tolerance, $"{key}={value}");
            Assert.AreEqual(Height * actor.Size("height"), points[1].Y - points[0].Y, Tolerance);
            Assert.AreEqual(points[0].Y, points.Min(p => p.Y));
            Assert.AreEqual(points[1].Y, points.Max(p => p.Y));
        }
    }

    [TestMethod]
    public void Shape_LinkedLegLimits_MatchDirectSegmentEditsWithoutExtraKey()
    {
        Assert.IsTrue(BodyCatalog.TryGet("thighLength", out var thigh));
        Assert.IsTrue(BodyCatalog.TryGet("calfLength", out var calf));
        foreach (double value in new[] { Math.Max(thigh.Min, calf.Min), Math.Min(thigh.Max, calf.Max) })
        {
            var linked = Neutral.Resize("legLength", value);
            var direct = Neutral.Resize(thigh.Key, value).Resize(calf.Key, value);
            Vector3[] points = [Point(.03f, 0), Point(.04f, .21f), Point(.04f, .3f), Point(.04f, .52f), Point(0, 1)];
            Vector3[] expected = [.. points];

            _ = new ReferenceMeshShape(linked, points);
            _ = new ReferenceMeshShape(direct, expected);

            Assert.IsFalse(linked.Body!.ContainsKey("legLength"));
            CollectionAssert.AreEqual(expected, points);
            Assert.IsTrue((points[3].Y - points[0].Y - Height * .52f) * Math.Sign(value - 1) > Tolerance);
        }
    }

    [TestMethod]
    public void Shape_TorsoLength_TranslatesHangingHandsWithShouldersInsteadOfStretchingFingers()
    {
        Assert.IsTrue(BodyCatalog.TryGet("torsoLength", out var spec));
        foreach (double value in new[] { spec.Min, spec.Max })
        {
            Vector3[] points = [Point(.15f, .48f), Point(.15f, .53f), Point(.1f, .655f),
                Point(.07f, .82f), Point(.04f, .48f)];
            _ = new ReferenceMeshShape(Neutral.Resize(spec.Key, value), points);

            float palm = points[1].Y - points[0].Y;
            Assert.AreEqual(.05f / .34f, palm / (points[3].Y - points[0].Y), .0001f);
            Assert.AreEqual(.05f / .175f, palm / (points[2].Y - points[0].Y), .0001f);
            Assert.IsTrue((points[0].Y - points[4].Y) * Math.Sign(value - 1) > .1f);
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void Shape_CombinedLimits_StayOrderedAndKeepLegsOnTheirOwnSide(bool large, bool wide)
    {
        var actor = Combined(large, wide);
        const int steps = 1000;
        foreach (float x in new[] { 0f, .003f, .018f, .04f, .065f, .08f, .105f, .16f })
        {
            var points = Enumerable.Range(0, steps + 1).Select(i => Point(x, (float)i / steps, .03f)).ToArray();
            _ = new ReferenceMeshShape(actor, points);

            Assert.AreEqual(Height * actor.Size("height"), points[^1].Y - points[0].Y, Tolerance);
            for (int i = 1; i <= steps; i++)
            {
                Assert.IsTrue(points[i].Y > points[i - 1].Y, $"x={x}, level={i}");
                Assert.IsTrue(x == 0 ? points[i].X == 0 : points[i].X > 0, $"x={x}, level={i}");
            }
        }
    }

    internal static Character Combined(bool large, bool wide)
    {
        var actor = Neutral;
        foreach (var spec in BodySpecs)
        {
            bool high = spec.Key.EndsWith("Width", StringComparison.Ordinal) ? wide : large;
            actor = actor.Resize(spec.Key, high ? spec.Max : spec.Min);
        }
        return actor;
    }

    [TestMethod]
    [DataRow(.014f, .055f)]
    [DataRow(.019f, .15f)]
    [DataRow(.026f, .435f)]
    [DataRow(.114f, .54f)]
    [DataRow(.072f, .635f)]
    [DataRow(.064f, .724f)]
    [DataRow(.028f, .843f)]
    [DataRow(.04f, .92f)]
    public void TransformNormal_MixedShape_RemainsPerpendicularToBothDeformedTangents(float x, float y)
    {
        var actor = Combined(false, true);
        var p = Point(x, y, .024f);
        var normal = Vector3.Normalize(new Vector3(2, 3, -1));
        var u = Vector3.Normalize(Vector3.Cross(normal, Vector3.UnitY));
        var v = Vector3.Cross(normal, u);
        const float step = .0006f;
        Vector3[] points = [p, p + step * u, p - step * u, p + step * v, p - step * v];

        var shape = new ReferenceMeshShape(actor, points);
        var actual = Vector3.Normalize(shape.TransformNormal(1, normal));
        var expected = Vector3.Normalize(Vector3.Cross(points[1] - points[2], points[3] - points[4]));

        Assert.IsTrue(Vector3.Distance(expected, actual) < .002f, $"{expected} vs {actual}");
        Assert.IsTrue(Vector3.Distance(actual, Vector3.Normalize(shape.TransformNormal(1, u))) > .1f);
    }
}
