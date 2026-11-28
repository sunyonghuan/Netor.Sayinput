using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class UpdatePackageRulesTests
{
    [TestMethod]
    public void IsSafeEntry_ShouldAllowApplicationFiles()
    {
        Assert.IsTrue(UpdatePackageRules.IsSafeEntry("./app/Sayinput.dll"));
        Assert.AreEqual("app/Sayinput.dll", UpdatePackageRules.Normalize("./app/Sayinput.dll"));
    }

    [TestMethod]
    public void IsSafeEntry_ShouldRejectModelsUpdatesAndTraversal()
    {
        Assert.IsFalse(UpdatePackageRules.IsSafeEntry("models/asr.gguf"));
        Assert.IsFalse(UpdatePackageRules.IsSafeEntry("updates/pending.json"));
        Assert.IsFalse(UpdatePackageRules.IsSafeEntry("../Sayinput.exe"));
        Assert.IsFalse(UpdatePackageRules.IsSafeEntry("C:/Windows/notepad.exe"));
        Assert.IsFalse(UpdatePackageRules.IsSafeEntry(""));
    }
}
