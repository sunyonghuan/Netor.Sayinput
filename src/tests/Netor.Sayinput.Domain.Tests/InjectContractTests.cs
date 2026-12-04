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

    /// <summary>
    /// 「缓冲为空」与「找不到窗口」是两件事。以前两者都报 TargetNotFound，
    /// 面板于是说“找不到目标输入框”，把用户引去查焦点而不是看缓冲。
    /// </summary>
    [TestMethod]
    public void NothingToSend_IsADistinctOutcome()
    {
        var result = InjectResult.NotDispatched(InjectOutcome.NothingToSend);

        Assert.AreEqual(InjectOutcome.NothingToSend, result.Outcome);
        Assert.AreNotEqual(InjectOutcome.TargetNotFound, result.Outcome);
        Assert.IsFalse(result.IsSuccess);
    }
}
