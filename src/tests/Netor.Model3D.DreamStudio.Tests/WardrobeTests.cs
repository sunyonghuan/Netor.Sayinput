using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Storage;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class WardrobeTests
{
    [TestMethod]
    public void Defaults_BothStartEmptyWithPreviousLooksSelectable()
    {
        var pack = PackageCodec.Defaults();
        Assert.AreEqual(PackageCodec.CurrentSchemaVersion, pack.SchemaVersion);
        Assert.AreEqual("jiangxue", pack.Character.Id);
        Assert.AreEqual(34, pack.Parts.Length);
        Assert.AreEqual(3, pack.Outfits.Length);
        Assert.AreEqual(5, pack.Clips.Length);
        Assert.IsEmpty(pack.Character.Wear);
        Assert.IsEmpty(Wardrobe.Bind(pack.Parts, pack.Character.Wear));
        string[] snow = ["pin-camellia-l", "wide-l", "wide-r", "red-top", "red-skirt", "night", "stone", "sash",
            "short-l", "short-r", "silk-l", "silk-r", "bell-r", "jade-r"];
        string[] moon = ["pin-jade-l", "slim-l", "slim-r", "moon-dress", "lake", "blue", "long-l", "long-r",
            "boots-l", "boots-r", "fan-r"];
        CollectionAssert.AreEqual(snow, pack.Outfits.Single(o => o.Id == "snow").Wear);
        CollectionAssert.AreEqual(moon, pack.Outfits.Single(o => o.Id == "moon").Wear);
    }

    [TestMethod]
    [DataRow("upper.body")]
    [DataRow("lower.body")]
    public void RemoveDress_EitherSlotAlsoReleasesOtherAndNeverRestoresPreviousClothing(string slot)
    {
        var editor = new StudioSession(PackageCodec.Defaults());
        editor.Wear(["red-top", "red-skirt", "bell-r"]);
        editor.Wear(["moon-dress"]);
        editor.Wear([], slot);
        CollectionAssert.AreEqual(new[] { "bell-r" }, editor.Actor.Wear);
        editor.Wear([], "face.ear.R");
        Assert.IsEmpty(editor.Actor.Wear);
        editor.Undo();
        editor.Undo();
        Assert.Contains("moon-dress", editor.Actor.Wear);
        editor.Redo();
        editor.Redo();
        Assert.IsEmpty(editor.Actor.Wear);
    }

    [TestMethod]
    public void ClearAll_OneUndoPreservesHeldPoseShapeAndLibrary()
    {
        var editor = new StudioSession(PackageCodec.Defaults());
        editor.EditActor(editor.Actor.Resize("forearmLength", 1.06));
        editor.Wear(editor.Package.Outfits.Single(o => o.Id == "moon").Wear);
        var before = editor.Actor;
        editor.Player.Seek(editor.Package.Clips[0], 810);
        editor.Player.Preview["smile"] = .2f;
        editor.EditActor(editor.Actor with { Wear = [] });
        Assert.IsEmpty(editor.Actor.Wear);
        editor.Undo();
        Assert.AreSame(before, editor.Actor);
        editor.Redo();
        Assert.AreSame(before.Body, editor.Actor.Body);
        Assert.AreEqual(PlayState.Held, editor.Player.State);
        Assert.AreEqual(810, editor.Player.Milliseconds);
        Assert.AreEqual(.2f, editor.Player.Weight("smile"));
        var reopened = new StudioSession(PackageCodec.Decode(PackageCodec.Encode(editor.Package)).Package);
        Assert.IsEmpty(reopened.Actor.Wear);
        Assert.AreEqual(1.06f, reopened.Actor.Size("forearmLength"));
        Assert.AreEqual(3, reopened.Package.Outfits.Length);
        Assert.AreEqual(1.06f, reopened.Actor.Size("forearmLength"));
    }

    [TestMethod]
    public void Reopen_SavedPackageWithHeadScaleAndParts_DoesNotRewriteOrMerge()
    {
        var pack = PackageCodec.Defaults();
        var actor = pack.Character.Resize("headScale", 1.12) with { Wear = ["moon-dress", "wide-r", "bell-l"] };
        var bytes = PackageCodec.Encode(pack with { Character = actor, Outfits = [] });
        var editor = new StudioSession(PackageCodec.Decode(bytes).Package);
        Assert.IsFalse(editor.Dirty);
        Assert.AreEqual(PackageCodec.CurrentSchemaVersion, editor.Package.SchemaVersion);
        Assert.AreEqual(PackageCodec.CurrentRig, editor.Package.Rig);
        Assert.AreEqual(1.12f, editor.Actor.Size("headScale"));
        CollectionAssert.AreEqual(actor.Wear, editor.Actor.Wear);
        CollectionAssert.AreEqual(bytes, PackageCodec.Encode(editor.Package));
    }
}
