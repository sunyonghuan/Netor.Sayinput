using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Tests;

[TestClass]
public sealed class ReferenceShapePresetStateTests
{
    private const string Hash = "C4C6A72C66943D5819D43E483E7595FD7461C0173EDBD60720CDDD22E7D73BC7";

    [TestMethod]
    public void Observe_FollowsValuesUndoAndRedoAgainstLastPersistedSnapshot()
    {
        var original = new Character("m", "Mesh", []);
        var state = new ReferenceShapePresetState();
        state.Observe(original, Hash);
        Assert.IsTrue(state.Dirty); // No preset has ever been saved.

        state.SaveBaseline(original, Hash);
        Assert.IsFalse(state.Dirty);
        var changed = original.Resize("eyeSize", 1.2);
        state.Observe(changed, Hash);
        Assert.IsTrue(state.Dirty);
        state.Observe(original, Hash); // Undo returns to persisted values.
        Assert.IsFalse(state.Dirty);
        state.Observe(changed, Hash); // Redo leaves a different in-memory shape.
        Assert.IsTrue(state.Dirty);
        state.Observe(original.Resize("eyeSize", 1.0), Hash);
        Assert.IsFalse(state.Dirty); // An explicit default multiplier is equivalent to a missing key.
    }

    [TestMethod]
    public void Observe_BindsSavedPresetToSourceFingerprint()
    {
        var original = new Character("m", "Mesh", []);
        var state = new ReferenceShapePresetState();
        state.Observe(original, Hash);
        state.SaveBaseline(original, Hash);
        Assert.IsFalse(state.Dirty);
        state.Observe(original, new string('0', 64));
        Assert.IsTrue(state.Dirty);
        state.Observe(original, Hash.ToLowerInvariant());
        Assert.IsFalse(state.Dirty);
        Assert.AreEqual(Hash, state.SourceSha256);
    }

    [TestMethod]
    public void SaveBaseline_OnlySuccessfulCallerCanEstablishCleanSnapshot()
    {
        var original = new Character("m", "Mesh", []);
        var edited = original.Resize("lipDepth", 1.1);
        var state = new ReferenceShapePresetState();
        state.SaveBaseline(original, Hash);
        state.Observe(edited, Hash);
        var savedDuringPicker = edited;
        state.Observe(original, Hash); // Any changes after the snapshot/save must stay dirty.
        state.SaveBaseline(savedDuringPicker, Hash);
        Assert.IsTrue(state.Dirty);
        state.Observe(savedDuringPicker, Hash);
        Assert.IsFalse(state.Dirty);
    }
}
