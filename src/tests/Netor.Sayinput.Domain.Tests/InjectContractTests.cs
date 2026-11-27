using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class InjectContractTests
{
    [TestMethod]
    public void CopiedForManualPaste_IsNotSuccessfulInjection()
    {
        var result = InjectResult.Copied;

        Assert.AreEqual(InjectOutcome.CopiedForManualPaste, result.Outcome);
        Assert.IsFalse(result.IsSuccess);
    }

    [TestMethod]
    public void Succeeded_IsSuccessfulInjection()
    {
        Assert.IsTrue(InjectResult.Success().IsSuccess);
    }
}
