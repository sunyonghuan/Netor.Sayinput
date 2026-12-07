using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 启动期界面回调队列。规则只有「开闸前入队、开闸后取走补发」，
/// 但正是这条规则挡住了「后台线程抢先初始化 Dispatcher 导致进程退出」。
/// 队列本身不执行回调——执行由 <see cref="UiDispatch"/> 在 UI 线程上做，故测试里显式调用。
/// </summary>
[TestClass]
public sealed class UiActionQueueTests
{
    private static int Drain(UiActionQueue queue)
    {
        var drained = queue.Close();
        foreach (var entry in drained)
        {
            entry.Action();
        }

        return drained.Count;
    }

    [TestMethod]
    public void TryEnqueue_BeforeClose_ShouldQueueAndReturnTrue()
    {
        var queue = new UiActionQueue();

        Assert.IsTrue(queue.TryEnqueue(() => { }, "A"));
        Assert.IsTrue(queue.TryEnqueue(() => { }, "B"));

        Assert.AreEqual(2, queue.Count);
        Assert.IsFalse(queue.IsClosed, "没开闸时新回调必须继续入队，不能漏掉");
    }

    [TestMethod]
    public void Close_ShouldDrainInFifoOrderAndCarryCaller()
    {
        var queue = new UiActionQueue();
        queue.TryEnqueue(() => { }, "First");
        queue.TryEnqueue(() => { }, "Second");

        var drained = queue.Close();

        Assert.AreEqual(2, drained.Count);
        Assert.AreEqual("First", drained[0].Caller, "必须保持入队顺序，否则界面会先看到旧状态");
        Assert.AreEqual("Second", drained[1].Caller);
        Assert.IsTrue(queue.IsClosed);
        Assert.AreEqual(0, queue.Count);
    }

    [TestMethod]
    public void Close_ShouldStopFurtherEnqueue()
    {
        var queue = new UiActionQueue();
        var ran = 0;
        queue.TryEnqueue(() => ran++, "Before");

        Drain(queue);
        var late = queue.TryEnqueue(() => ran++, "After");

        Assert.IsFalse(late, "开闸后必须交回调用方直接投递，不能再压进队列等下次补发");
        Assert.AreEqual(1, ran);
    }

    [TestMethod]
    public void Close_Twice_ShouldNotHandOutSameEntriesAgain()
    {
        var queue = new UiActionQueue();
        var runs = 0;
        queue.TryEnqueue(() => runs++, "Once");

        Drain(queue);
        var second = queue.Close();

        Assert.AreEqual(1, runs, "重跑补发不能把同一条回调再执行一遍");
        Assert.AreEqual(0, second.Count);
    }

    [TestMethod]
    public void Close_WhenEmpty_ShouldStillOpenGate()
    {
        var queue = new UiActionQueue();

        var drained = queue.Close();

        Assert.AreEqual(0, drained.Count);
        Assert.IsTrue(queue.IsClosed, "即使没有积压也要开闸，否则后续回调会一直卡在队列里");
    }

    [TestMethod]
    public void TryEnqueue_ShouldNotInvokeAction()
    {
        var queue = new UiActionQueue();
        var ran = false;

        queue.TryEnqueue(() => ran = true, "Deferred");

        Assert.IsFalse(ran, "入队不等于执行；在错误线程上执行正是要避免的");
    }

    [TestMethod]
    public void TryEnqueue_NullAction_ShouldThrow()
    {
        var queue = new UiActionQueue();

        Assert.ThrowsExactly<ArgumentNullException>(() => queue.TryEnqueue(null!, "Null"));
    }
}
