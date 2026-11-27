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
        Assert.AreEqual(InjectDeliveryState.NotDispatched, result.Delivery);
        Assert.IsFalse(result.IsSuccess);
    }

    [TestMethod]
    public void Succeeded_IsSuccessfulInjection()
    {
        var result = InjectResult.Success;

        Assert.AreEqual(InjectOutcome.Succeeded, result.Outcome);
        Assert.AreEqual(InjectDeliveryState.Confirmed, result.Delivery);
        Assert.IsTrue(result.IsSuccess);
    }

    [TestMethod]
    public void DeliveryUnknown_IsNotSuccessful()
    {
        var result = InjectResult.Unknown();

        Assert.AreEqual(InjectOutcome.DeliveryUnknown, result.Outcome);
        Assert.AreEqual(InjectDeliveryState.Unknown, result.Delivery);
        Assert.IsFalse(result.IsSuccess);
    }

    [TestMethod]
    public void CancelledBeforeDispatch_IsNotSuccessful()
    {
        var result = InjectResult.NotDispatched(InjectOutcome.CancelledBeforeDispatch);

        Assert.AreEqual(InjectOutcome.CancelledBeforeDispatch, result.Outcome);
        Assert.AreEqual(InjectDeliveryState.NotDispatched, result.Delivery);
        Assert.IsFalse(result.IsSuccess);
    }
}
