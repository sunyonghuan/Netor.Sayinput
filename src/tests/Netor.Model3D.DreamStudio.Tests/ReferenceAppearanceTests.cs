using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using TKCode.Arc.Graphics3D;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class ReferenceAppearanceTests
{
    private static Character Default => new("mesh", "standing", []);

    private static ReferenceMesh Triangle() => ObjMeshReader.Parse(new StringReader("""
        v 0 0 0
        v 0 1 0
        v 0.2 0.7 0
        vn 0 0 1
        f 1//1 2//1 3//1
        """), "standing");

    private static PhongMaterial Current(WorkbenchReferenceLayer layer) => (PhongMaterial)layer.Current!.Material!;

    [TestMethod]
    public void Supports_OnlySixAppearanceKeys_AreAlsoShapeKeys()
    {
        string[] keys = ["skinR", "skinG", "skinB", "skinWarmth", "skinLight", "skinGloss"];
        foreach (string key in keys) Assert.IsTrue(ReferenceMeshShape.Supports(key), key);
        foreach (var spec in BodyCatalog.All)
            Assert.AreEqual(keys.Contains(spec.Key), ReferenceAppearance.Supports(spec.Key), spec.Key);
        Assert.IsFalse(ReferenceAppearance.Supports("SkinR"));
        Assert.IsFalse(ReferenceAppearance.Supports("skinMap"));
    }

    [TestMethod]
    public void Show_DefaultAndReset_KeepUntexturedPlaster()
    {
        using var layer = new WorkbenchReferenceLayer(new Scene());
        using var plaster = Figure.CreatePlaster();
        var edited = Default.Resize("skinR", 0).Resize("skinGloss", 2);

        layer.Show(Triangle(), edited);
        layer.ShowShape(BodyCatalog.Reset(edited, BodyGroup.Skin));

        var result = Current(layer);
        Assert.AreEqual(plaster.Color, result.Color);
        Assert.AreEqual(plaster.Specular, result.Specular);
        Assert.AreEqual(plaster.Shininess, result.Shininess);
        Assert.AreEqual(Side.Double, result.Side);
        Assert.IsFalse(result.VertexColors);
        Assert.IsNull(result.Map);
    }

    [TestMethod]
    [DataRow("skinR", 0.0, 0x00C4C4)]
    [DataRow("skinR", 1.3, 0xFFC4C4)]
    [DataRow("skinG", 0.0, 0xC400C4)]
    [DataRow("skinG", 1.3, 0xC4FFC4)]
    [DataRow("skinB", 0.0, 0xC4C400)]
    [DataRow("skinB", 1.3, 0xC4C4FF)]
    [DataRow("skinWarmth", .8, 0x9DC4EB)]
    [DataRow("skinWarmth", 1.2, 0xEBC49D)]
    [DataRow("skinLight", .7, 0x898989)]
    [DataRow("skinLight", 1.3, 0xFFFFFF)]
    public void Show_ChannelLimits_TintWholeSurface(string key, double value, int expected)
    {
        using var layer = new WorkbenchReferenceLayer(new Scene());

        layer.Show(Triangle(), Default.Resize(key, value));

        Assert.AreEqual(ColorF.FromHex((uint)expected), Current(layer).Color);
    }

    [TestMethod]
    public void Show_CombinedTint_ClampsAfterMultiplicationAndPreservesBlack()
    {
        using var layer = new WorkbenchReferenceLayer(new Scene());
        var actor = Default.Resize("skinLight", 1.3).Resize("skinWarmth", 1.2)
            .Resize("skinR", 1.3).Resize("skinG", .5).Resize("skinB", .75);

        layer.Show(Triangle(), actor);
        Assert.AreEqual(ColorF.FromHex(0xFF7F99), Current(layer).Color);
        layer.ShowShape(actor.Resize("skinR", 0).Resize("skinG", 0).Resize("skinB", 0));

        Assert.AreEqual(ColorF.FromHex(0), Current(layer).Color);
        Assert.IsNull(Current(layer).Map);
    }

    [TestMethod]
    [DataRow(0.0, 0f, 1f)]
    [DataRow(.5, .00325f, 3f)]
    [DataRow(2.0, .052f, 33f)]
    public void Show_Gloss_ChangesSpecularAndShininessOnly(double gloss, float specular, float shininess)
    {
        using var layer = new WorkbenchReferenceLayer(new Scene());

        layer.Show(Triangle(), Default.Resize("skinGloss", gloss));

        var result = Current(layer);
        Assert.AreEqual(ColorF.FromHex(0xC4C4C4), result.Color);
        Assert.AreEqual(new Vector3(specular), result.Specular.ToVector3());
        Assert.AreEqual(shininess, result.Shininess);
    }

    [TestMethod]
    public void Rollback_ReleasesOnlyFailedFrameAndRestoresTintAndFingerprint()
    {
        using var layer = new WorkbenchReferenceLayer(new Scene());
        var actor = Default.Resize("skinB", 0);
        string fingerprint = new('A', 64);
        layer.Show(Triangle(), actor, fingerprint);
        var original = layer.Current!;
        var tint = Current(layer);

        layer.Show(Triangle(), Default.Resize("skinGloss", 2), new string('B', 64));
        var failed = layer.Current!;
        var glossy = Current(layer);
        Assert.IsFalse(layer.Rollback(original));
        Assert.IsFalse(glossy.IsDisposed);
        Assert.IsTrue(layer.Rollback(failed));

        Assert.IsTrue(glossy.IsDisposed);
        Assert.IsTrue(failed.Geometry.IsDisposed);
        Assert.AreSame(original, layer.Current);
        Assert.AreSame(actor, layer.CurrentShape);
        Assert.AreEqual(fingerprint, layer.SourceSha256);
        Assert.AreSame(tint, Current(layer));
        Assert.IsFalse(tint.IsDisposed);
        Assert.AreEqual(ColorF.FromHex(0xC4C400), tint.Color);
        Assert.AreEqual(9f, tint.Shininess);
    }

    [TestMethod]
    public void ShowShape_InvalidEditKeepsFrames_EvictionAndCloseReleaseMaterials()
    {
        using var layer = new WorkbenchReferenceLayer(new Scene());
        layer.Show(Triangle(), Default);
        var first = Current(layer);
        layer.ShowShape(Default.Resize("skinLight", .8));
        var second = Current(layer);

        Assert.ThrowsExactly<InvalidDataException>(() => layer.ShowShape(Default.Resize("skinGloss", 3)));
        Assert.AreSame(second, Current(layer));
        Assert.IsFalse(first.IsDisposed);
        layer.ShowShape(Default);
        var third = Current(layer);
        Assert.IsTrue(first.IsDisposed);
        Assert.IsFalse(second.IsDisposed);
        Assert.IsFalse(third.IsDisposed);

        layer.Dispose();
        Assert.IsTrue(second.IsDisposed);
        Assert.IsTrue(third.IsDisposed);
    }
}
