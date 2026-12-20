using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests.Integration;

[TestClass]
[TestCategory("Integration")]
public sealed class ReferenceFaceShapeTests
{

    private static readonly string[] Keys =
    [
        "faceWidth", "jawWidth", "chinDepth", "cheekWidth", "noseTip", "mouthWidth", "eyeSpacing",
        "cheekDepth", "eyeDepth", "noseHeight", "noseBridge", "noseWing", "lipDepth",
        "foreheadHeight", "foreheadDepth", "chinLength", "earHeight", "earSpread",
        "eyeSize", "eyeTilt", "lidHeight", "upperLip", "lowerLip", "lipCurve"
    ];

    [TestMethod]
    public async Task Shape_PortraitExtremes_PreserveHeightWindingAndPresetAsync()
    {
        string? path = Environment.GetEnvironmentVariable("DREAMSTUDIO_M9_OBJ");
        if (string.IsNullOrWhiteSpace(path))
        {
            Assert.Inconclusive("需要本机 02 无发版 OBJ。");
            return;
        }
        var (mesh, sha) = ObjMeshReader.ReadWithHash(path, CancellationToken.None);
        var neutral = new Character("mesh", "参考模型", []);
        using var baseline = new ReferenceMeshGeometry(mesh, false, neutral);
        var low = neutral;
        var high = neutral;
        foreach (string key in Keys)
        {
            Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
            low = low.Resize(key, spec.Min);
            high = high.Resize(key, spec.Max);
            Check(neutral.Resize(key, spec.Min), key);
            Check(neutral.Resize(key, spec.Max), key);
        }
        var lowNew = neutral;
        var highNew = neutral;
        foreach (string key in Keys.Where(key => key is "eyeSize" or "eyeTilt" or "lidHeight" or "upperLip" or "lowerLip" or "lipCurve"))
        {
            Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
            lowNew = lowNew.Resize(key, spec.Min);
            highNew = highNew.Resize(key, spec.Max);
        }
        Check(lowNew, "new-keys-low");
        Check(highNew, "new-keys-high");
        foreach (string combinedKey in new[] { "eyeSize", "eyeTilt", "lidHeight" })
        {
            var combined = neutral;
            foreach (string key in new[] { "eyeSize", "eyeTilt", "lidHeight" })
            {
                Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
                combined = combined.Resize(key, key == combinedKey ? spec.Max : spec.Min);
            }
            Check(combined, "eye-sweep:" + combinedKey);
        }
        var portrait = neutral;
        foreach (string key in Keys.Where(key => key is "eyeSpacing" or "eyeDepth" or "mouthWidth" or "lipDepth" or
                     "eyeSize" or "eyeTilt" or "lidHeight" or "upperLip" or "lowerLip" or "lipCurve"))
        {
            Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
            portrait = portrait.Resize(key, key is "eyeSize" or "eyeTilt" or "lidHeight" or "upperLip" or "lowerLip" or "lipCurve"
                ? spec.Max : spec.Min);
        }
        Check(portrait, "eyes-lips-combined");
        var eyeBoundary = neutral;
        foreach (string key in new[] { "eyeSpacing", "eyeDepth", "eyeSize", "eyeTilt", "lidHeight" })
        {
            Assert.IsTrue(BodyCatalog.TryGet(key, out var spec));
            eyeBoundary = eyeBoundary.Resize(key, spec.Min);
        }
        Check(eyeBoundary, "eyes-all-min");

        // Baseline limitation: all previous face keys at minimum fold triangle 3970 along side neck; do not assert that unsafe inherited combination.
        var preset = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.shape.json");
        try
        {
            await ReferenceShapePresetStore.SaveAsAsync(preset, sha, high, CancellationToken.None);
            var loaded = await ReferenceShapePresetStore.LoadAsync(preset, sha, neutral, CancellationToken.None);
            foreach (string key in Keys) Assert.AreEqual(high.Size(key), loaded.Size(key));
        }
        finally { File.Delete(preset); }

        void Check(Character actor, string tag)
        {
            using var deformed = Create(actor, tag);
            var original = baseline.Surface.GetAttribute(BufferGeometry.Position)!;
            var points = deformed.Surface.GetAttribute(BufferGeometry.Position)!;
            var normals = deformed.Surface.GetAttribute(BufferGeometry.Normal)!;
            bool vertical = actor.Body is not null && actor.Body.Any(pair =>
                pair.Value != 1 && ReferenceFaceShape.Supports(pair.Key));
            float max = 0;
            for (int i = 0; i < points.Count; i += 3)
            {
                var a = original.GetVector3(i);
                var b = points.GetVector3(i);
                var before = Vector3.Cross(original.GetVector3(i + 1) - a, original.GetVector3(i + 2) - a);
                var after = Vector3.Cross(points.GetVector3(i + 1) - b, points.GetVector3(i + 2) - b);
                if (before.LengthSquared() > 1e-14f && Vector3.Dot(before, after) <= 0)
                    Assert.Fail($"{tag} 面 {i / 3 + 1} 翻转或退化，before={before}, after={after}, body={string.Join(",", actor.Body!.Select(x => $"{x.Key}={x.Value}"))}");
                for (int j = i; j < i + 3; j++)
                {
                    Vector3 p = original.GetVector3(j), q = points.GetVector3(j);
                    bool outsideFace = p.Y < .342f * CharacterRig.BaseHeight || p.Y > .471f * CharacterRig.BaseHeight;
                    if ((!vertical && p.Y != q.Y) || (outsideFace && p != q)) Assert.Fail($"{tag} 非面部区域移动");
                    max = Math.Max(max, Vector3.Distance(p, q));
                    if (!(Math.Abs(normals.GetVector3(j).LengthSquared() - 1) < .0001f)) Assert.Fail(tag);
                }
            }
            foreach (string key in new[] { "eyeSize", "eyeTilt", "lidHeight", "upperLip", "lowerLip", "lipCurve" }
                         .Where(key => actor.Size(key) != 1))
            {
                var withoutBody = new Dictionary<string, double>(actor.Body ?? []);
                withoutBody.Remove(key);
                var withoutKey = actor with { Body = withoutBody.Count == 0 ? null : withoutBody };
                using var beforeOneKey = new ReferenceMeshGeometry(mesh, false, withoutKey);
                var oneKeyPositions = beforeOneKey.Surface.GetAttribute(BufferGeometry.Position)!;
                for (int index = 0; index < points.Count; index += 3)
                {
                    Vector3 centre = (original.GetVector3(index) + original.GetVector3(index + 1) + original.GetVector3(index + 2)) / 3;
                    float x = Math.Abs(centre.X / CharacterRig.BaseHeight);
                    float y = centre.Y / CharacterRig.BaseHeight + .5f;
                    bool eyeKey = key is "eyeSize" or "eyeTilt" or "lidHeight";
                    bool insideLandmark = eyeKey
                        ? x <= .041f && y is >= .890f and <= .930f
                        : x <= .038f && y is >= .853f and <= .892f;
                    if (insideLandmark) continue;
                    if (Vector3.DistanceSquared(oneKeyPositions.GetVector3(index), points.GetVector3(index)) > 1e-10f)
                        Assert.Fail($"{tag} {key} 在局部地标外发生叠加串扰，角点 {index}");
                }
            }
            Assert.IsTrue(max > .0005f, tag);
        }

        ReferenceMeshGeometry Create(Character actor, string tag)
        {
            try { return new ReferenceMeshGeometry(mesh, false, actor); }
            catch (Exception ex) { throw new InvalidDataException($"{tag}: {ex.Message}", ex); }
        }
    }
}
