using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class ReferenceFaceShapeTests
{
    [TestMethod]
    public void Supports_OnlyVerifiedStaticMeshParameters_LeavesIrisUntilSemanticBinding()
    {
        Assert.IsTrue(ReferenceFaceShape.Supports("eyeSize"));
        Assert.IsTrue(ReferenceFaceShape.Supports("eyeTilt"));
        Assert.IsTrue(ReferenceFaceShape.Supports("lidHeight"));
        Assert.IsTrue(ReferenceFaceShape.Supports("upperLip"));
        Assert.IsTrue(ReferenceFaceShape.Supports("lowerLip"));
        Assert.IsTrue(ReferenceFaceShape.Supports("lipCurve"));
        Assert.IsFalse(ReferenceFaceShape.Supports("irisSize"));
    }

    [TestMethod]
    [DataRow("cheekDepth", .024f, .891f, 1)]
    [DataRow("eyeDepth", .019f, .906f, -1)]
    [DataRow("noseHeight", .002f, .891f, 1)]
    [DataRow("noseBridge", .002f, .900f, 1)]
    [DataRow("noseWing", .008f, .883f, 0)]
    [DataRow("lipDepth", .004f, .870f, 1)]
    public void Apply_FacialLandmarks_MoveSymmetricallyAndOnlyOnFront(string key, float x, float level, int depth)
    {
        var neutral = new Character("mesh", "参考模型", []);
        Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
        Vector3 Point(float side, float z) => new Vector3(side, level - .5f, z) * CharacterRig.BaseHeight;
        Vector3[] rest = [Point(x, .05f), Point(-x, .05f), Point(x, -.05f), Vector3.Zero, Point(0, .05f)];
        Assert.IsNull(ReferenceFaceShape.Apply(neutral, rest));
        foreach (double value in new[] { spec.Min, spec.Max })
        {
            Vector3[] points = [.. rest];
            Assert.IsNotNull(ReferenceFaceShape.Apply(neutral.Resize(key, value), points));
            var delta = points[0] - rest[0];
            Assert.AreEqual(new Vector3(-delta.X, 0, delta.Z), points[1] - rest[1]);
            Assert.AreEqual(0f, delta.Y);
            Assert.AreEqual(rest[2], points[2]);
            Assert.AreEqual(rest[3], points[3]);
            if (depth == 0)
            {
                Assert.AreEqual(Math.Sign(value - 1), Math.Sign(delta.X));
                Assert.AreEqual(0f, delta.Z);
                Assert.AreEqual(rest[4], points[4]);
            }
            else
            {
                Assert.AreEqual(0f, delta.X);
                Assert.AreEqual(depth * Math.Sign(value - 1), Math.Sign(delta.Z));
            }
        }
    }

    [TestMethod]
    [DataRow("foreheadHeight", .008f, .941f, .058f, 0, 1, 0)]
    [DataRow("foreheadDepth", .008f, .941f, .058f, 0, 0, 1)]
    [DataRow("chinLength", .004f, .857f, .044f, 0, -1, 0)]
    [DataRow("earHeight", .047f, .905f, -.004f, 0, 1, 0)]
    [DataRow("earSpread", .047f, .905f, -.004f, 1, 0, 0)]
    public void Apply_ContourExtremes_RespectAxesAndMirror(string key, float x, float y, float z, int dx, int dy, int dz)
    {
        var neutral = new Character("mesh", "参考模型", []);
        Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
        Vector3 Point(float a, float b, float c) => new Vector3(a, b - .5f, c) * CharacterRig.BaseHeight;
        Vector3[] rest = [Point(x, y, z), Point(-x, y, z), Point(0, .885f, .061f), Point(0, 1, 0), Point(0, .80f, 0)];
        foreach (double value in new[] { spec.Min, spec.Max })
        {
            Vector3[] points = [.. rest];
            Assert.IsNotNull(ReferenceFaceShape.Apply(neutral.Resize(key, value), points));
            var delta = points[0] - rest[0];
            int sign = Math.Sign(value - 1);
            Assert.AreEqual((dx * sign, dy * sign, dz * sign), (Math.Sign(delta.X), Math.Sign(delta.Y), Math.Sign(delta.Z)));
            Assert.AreEqual(new Vector3(-delta.X, delta.Y, delta.Z), points[1] - rest[1]);
            for (int i = 2; i < rest.Length; i++) Assert.AreEqual(rest[i], points[i]);
        }
    }

    [TestMethod]
    [DataRow("eyeSize", .028f, .9075f, .047f, 0, 1)]
    [DataRow("eyeTilt", .028f, .9075f, .047f, 1, 1)]
    [DataRow("lidHeight", .0205f, .910f, .047f, 1, 1)]
    [DataRow("upperLip", .010f, .875f, .052f, 2, 1)]
    [DataRow("lowerLip", .010f, .864f, .052f, 2, 1)]
    [DataRow("lipCurve", .006f, .875f, .052f, 2, 1)]
    public void Apply_EyeAndLipContours_ChangeOnlyTheirLandmarksAndMirror(string key, float x, float y, float z, int axis, int sign)
    {
        var neutral = new Character("mesh", "参考模型", []);
        Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
        Vector3 Point(float a, float b, float c) => new Vector3(a, b - .5f, c) * CharacterRig.BaseHeight;
        Vector3[] rest =
        [
            Point(x, y, z), Point(-x, y, z), Point(0, .885f, .061f),
            Point(0, .94f, .061f), Point(0, .80f, .05f), Point(x, y + .06f, z)
        ];
        foreach (double value in new[] { spec.Min, spec.Max })
        {
            Vector3[] points = [.. rest];
            Assert.IsNotNull(ReferenceFaceShape.Apply(neutral.Resize(key, value), points));
            var delta = points[0] - rest[0];
            int direction = Math.Sign(value - 1);
            if (axis == 0) Assert.AreEqual(sign * direction, Math.Sign(delta.X));
            else if (axis == 1) Assert.AreEqual(sign * direction, Math.Sign(delta.Y));
            else Assert.AreEqual(sign * direction, Math.Sign(delta.Z));
            Assert.AreEqual(new Vector3(-delta.X, delta.Y, delta.Z), points[1] - rest[1]);
            for (int i = 2; i < rest.Length; i++) Assert.AreEqual(rest[i], points[i]);
        }
    }
}
