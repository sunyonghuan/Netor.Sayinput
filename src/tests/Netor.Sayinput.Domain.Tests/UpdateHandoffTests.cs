using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class UpdateHandoffTests
{
    [TestMethod]
    public void Decide_ShouldRelaunchPreviousWhenApplyFails()
    {
        Assert.AreEqual(UpdateHandoffAction.RelaunchPrevious, UpdateHandoff.Decide(false, false, false));
    }

    [TestMethod]
    public void Decide_ShouldFinishWhenHealthy()
    {
        Assert.AreEqual(UpdateHandoffAction.Done, UpdateHandoff.Decide(true, true, true));
    }

    [TestMethod]
    public void Decide_ShouldRollbackWhenNewProcessExitsBeforeHealth()
    {
        Assert.AreEqual(UpdateHandoffAction.RollbackAndRelaunch, UpdateHandoff.Decide(true, false, true));
        Assert.AreEqual(UpdateHandoffAction.Wait, UpdateHandoff.Decide(true, false, false));
    }
}
