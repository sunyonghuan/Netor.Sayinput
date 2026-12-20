using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class ReferenceShapeGestureTests
{
    [TestMethod]
    public void Begin_RapidSwitch_CommitsLastWaistBeforeHipAndKeepsTwoUndoSteps()
    {
        var editor = new StudioSession(new StudioPackage(PackageRules.CurrentSchemaVersion,
            PackageRules.CurrentRig, new Character("mesh", "预览", []), [], [], []));
        var gesture = new ReferenceShapeGesture();
        (string Key, double Value)? pending = null;
        void Commit()
        {
            if (pending is not { } item) return;
            editor.EditActor(editor.Actor.Resize(item.Key, item.Value), item.Key);
            editor.EndGesture();
            pending = null;
        }
        void Change(string key, double value)
        {
            gesture.Begin(key, Commit);
            pending = (key, value);
        }

        Change("waistWidth", .95);
        Change("waistWidth", .87);
        Assert.IsFalse(editor.CanUndo);
        Change("hipWidth", 1.08);
        Assert.AreEqual(.87f, editor.Actor.Size("waistWidth"));
        Assert.IsFalse(gesture.Owns("waistWidth"));
        Assert.IsTrue(gesture.Owns("hipWidth"));
        Commit();
        gesture.Clear();
        editor.Undo();
        Assert.AreEqual(.87f, editor.Actor.Size("waistWidth"));
        Assert.AreEqual(1f, editor.Actor.Size("hipWidth"));
        editor.Undo();
        Assert.IsFalse(editor.CanUndo);
        Assert.IsNull(editor.Actor.Body);
        editor.Redo();
        editor.Redo();
        Assert.AreEqual(.87f, editor.Actor.Size("waistWidth"));
        Assert.AreEqual(1.08f, editor.Actor.Size("hipWidth"));
    }

    [TestMethod]
    public void Begin_RefillDuringSwitch_ProtectsNewSliderAndIgnoresCancelledGesture()
    {
        var gesture = new ReferenceShapeGesture();
        int commits = 0;
        void Commit()
        {
            commits++;
            Assert.AreEqual("chestDepth", gesture.ActiveKey);
        }
        gesture.Begin("shoulderWidth", Commit);
        gesture.Begin("chestDepth", Commit);
        gesture.Clear();
        gesture.Begin("hipDepth", Commit);
        Assert.IsFalse(gesture.Owns("chestDepth"));
        Assert.AreEqual(1, commits);
    }
}
