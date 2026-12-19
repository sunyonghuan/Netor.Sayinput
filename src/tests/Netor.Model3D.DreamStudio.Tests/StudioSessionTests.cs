using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Storage;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class StudioSessionTests
{
    private static StudioSession Paused()
    {
        var editor = new StudioSession(PackageCodec.Defaults());
        editor.Player.Seek(editor.Package.Clips.Single(c => c.Id == "wave"), 810);
        return editor;
    }

    [TestMethod]
    public void SwapLeft_PreservesRightAndHandAndCursor()
    {
        var editor = Paused();
        editor.Wear(editor.Package.Outfits.Single(o => o.Id == "snow").Wear);
        var original = Wardrobe.Bind(editor.Package.Parts, editor.Actor.Wear);
        editor.Wear(["slim-l"]);
        var result = Wardrobe.Bind(editor.Package.Parts, editor.Actor.Wear);

        Assert.AreEqual("slim-l", result["arm.sleeve.L"].Id);
        foreach (string slot in original.Keys.Where(key => key != "arm.sleeve.L")) Assert.AreSame(original[slot], result[slot]);
        Assert.AreEqual(810, editor.Player.Milliseconds);
        Assert.AreEqual(PlayState.Held, editor.Player.State);
        Assert.AreEqual(1f, editor.Player.Weight("wave"));
    }

    [TestMethod]
    public void Outfit_DoesNotLeaveATornDress()
    {
        var editor = Paused();
        editor.Wear(["pin-camellia-l", "pin-camellia-r", "red-top", "red-skirt"]);
        editor.Wear(editor.Package.Outfits.Single(o => o.Id == "moon").Wear);
        Assert.Contains("pin-camellia-r", editor.Actor.Wear);
        Assert.Contains("pin-jade-l", editor.Actor.Wear);
        Assert.DoesNotContain("pin-camellia-l", editor.Actor.Wear);
        Assert.DoesNotContain("red-top", editor.Actor.Wear);
        editor.Wear(["red-skirt"]);

        Assert.DoesNotContain("moon-dress", editor.Actor.Wear);
        Assert.Contains("slim-r", editor.Actor.Wear);
        Assert.Contains("red-skirt", editor.Actor.Wear);
    }

    [TestMethod]
    public void InvalidPair_NoPartialChangeOrUndo()
    {
        var editor = Paused();
        var before = editor.Actor;
        Assert.Throws<InvalidDataException>(() => editor.Wear(["boots-r", "silk-r"]));
        Assert.Throws<InvalidDataException>(() => editor.Wear(["boots-r", "absent"]));

        Assert.AreSame(before, editor.Actor);
        Assert.IsFalse(editor.CanUndo);
    }

    [TestMethod]
    public void CharacterSwitch_DoesNotSetStartupOrLosePreviousEdits()
    {
        var editor = Paused();
        editor.Wear(["slim-l"]);
        editor.Choose("xiaoyue");

        Assert.AreEqual("jiangxue", editor.Package.StartCharacter);
        Assert.AreEqual(PlayState.Idle, editor.Player.State);
        editor.Choose("jiangxue");
        Assert.Contains("slim-l", editor.Actor.Wear);
    }

    [TestMethod]
    public void BadReload_PreservesHistoryAndHeldPose()
    {
        var editor = Paused();
        editor.Wear(["wide-l"]);
        editor.Wear(["slim-l"]);
        var pack = editor.Package;
        Assert.Throws<InvalidDataException>(() => editor.Reload(pack with { Rig = "q-v2" }));

        Assert.AreSame(pack, editor.Package);
        Assert.IsTrue(editor.Dirty);
        Assert.AreEqual(810, editor.Player.Milliseconds);
        editor.Undo();
        Assert.Contains("wide-l", editor.Actor.Wear);
    }

    [TestMethod]
    public void CompatibleReload_PreservesTimeUntilClipDisappears()
    {
        var editor = Paused();
        editor.Wear(["slim-l"]);
        editor.Reload(PackageCodec.Defaults());

        Assert.IsFalse(editor.CanUndo);
        Assert.IsFalse(editor.Dirty);
        Assert.AreEqual(810, editor.Player.Milliseconds);
        editor.Reload(editor.Package with { Clips = [] });
        Assert.AreEqual(PlayState.Idle, editor.Player.State);
    }

    [TestMethod]
    public void Drag_CoalescesAndResetsDirtyAtSavedPoint()
    {
        var editor = Paused();
        var before = editor.Actor;
        foreach (double length in new[] { 1.01, 1.05, 1.15 })
            editor.EditActor(editor.Actor.Resize("forearmLength", length), "forearmLength");
        editor.EndGesture();
        editor.MarkSaved();
        editor.Undo();

        Assert.AreSame(before, editor.Actor);
        Assert.IsTrue(editor.Dirty);
        Assert.IsFalse(editor.CanUndo);
        editor.Redo();
        Assert.IsFalse(editor.Dirty);
    }

    [TestMethod]
    public void LegLength_ScalesBothSegmentsAndKeepsThighWhenCalfChanges()
    {
        var actor = Paused().Actor;
        var shorter = actor.Resize("calfLength", .9);
        var resized = shorter.Resize("legLength", 1.05);
        var rig = new CharacterRig(resized);

        Assert.AreEqual(new CharacterRig(actor).Thigh, new CharacterRig(shorter).Thigh);
        Assert.AreEqual(new CharacterRig(actor).Waist + .135f, rig.Waist, .0001f);
        Assert.AreEqual(.9f, rig.Calf / rig.Thigh, .0001f);
        Assert.AreEqual(2.7f * 1.05f, rig.Hip - CharacterRig.Ankle, .0001f);
    }

    [TestMethod]
    public void SmileEdit_UndoRedoAndReopenOnlyAffectsSmile()
    {
        var editor = Paused();
        var clip = editor.Player.Current!;
        editor.EditClip(ClipSampler.SetKey(clip, "smile", 810, .2));
        editor.Undo();
        Assert.AreEqual(.65f, editor.Player.Weight("smile"));
        editor.Redo();
        var reopened = new StudioSession(PackageCodec.Decode(PackageCodec.Encode(editor.Package)));

        Assert.AreEqual(PlayState.Idle, reopened.Player.State);
        reopened.Player.Seek(reopened.Package.Clips[0], 810);
        Assert.AreEqual(.2f, reopened.Player.Weight("smile"));
        Assert.AreEqual(1f, reopened.Player.Weight("wave"));
    }
}
