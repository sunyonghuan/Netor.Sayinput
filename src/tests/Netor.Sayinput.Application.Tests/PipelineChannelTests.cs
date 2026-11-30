using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Domain.Events;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class PipelineChannelTests
{
    [TestMethod]
    public async Task WriteAsync_ReadAsync_TransfersEvent()
    {
        var pipeline = new PipelineChannel();
        var expected = new AppStartedEvent();
        await pipeline.WriteAsync(expected);
        var actual = await pipeline.Reader.ReadAsync();
        Assert.AreSame(expected, actual);
    }

    [TestMethod]
    public async Task WriteAsync_WhenCapacityReached_AppliesBackpressure()
    {
        var pipeline = new PipelineChannel();
        for (var i = 0; i < 1024; i++)
        {
            await pipeline.WriteAsync(new AppStartedEvent());
        }

        using var cts = new CancellationTokenSource();
        var pending = pipeline.WriteAsync(new AppStartedEvent(), cts.Token).AsTask();
        Assert.IsFalse(pending.IsCompleted);
        var first = await pipeline.Reader.ReadAsync();
        await pending;
        Assert.IsInstanceOfType<AppStartedEvent>(first);
    }

    [TestMethod]
    public async Task WriteAsync_WhenCancelledWhileFull_ThrowsAndDoesNotEnqueue()
    {
        var pipeline = new PipelineChannel();
        for (var i = 0; i < 1024; i++)
        {
            await pipeline.WriteAsync(new AppStartedEvent());
        }

        using var cts = new CancellationTokenSource();
        var pending = pipeline.WriteAsync(new AppStartedEvent(), cts.Token).AsTask();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await pending);
        Assert.AreEqual(1024, pipeline.Reader.Count);
    }

    [TestMethod]
    public async Task TryComplete_ClosesWriterAfterBufferedEventsAreRead()
    {
        var pipeline = new PipelineChannel();
        await pipeline.WriteAsync(new AppStartedEvent());
        Assert.IsTrue(pipeline.TryComplete());
        Assert.IsTrue(await pipeline.Reader.WaitToReadAsync());
        Assert.IsTrue(pipeline.Reader.TryRead(out _));
        Assert.IsFalse(await pipeline.Reader.WaitToReadAsync());
        await Assert.ThrowsExactlyAsync<System.Threading.Channels.ChannelClosedException>(
            async () => await pipeline.WriteAsync(new AppStartedEvent()));
    }

    [TestMethod]
    public void UrgentEvent_CancelsCurrentOperation_AndNextOperationIsFresh()
    {
        var channel = new PipelineChannel();
        var first = channel.BeginOperation(CancellationToken.None);
        Assert.IsFalse(first.IsCancellationRequested);
        Assert.IsTrue(channel.TryWrite(new SessionCancelledEvent("test")));
        Assert.IsTrue(first.IsCancellationRequested);
        channel.EndOperation(first);

        var second = channel.BeginOperation(CancellationToken.None);
        Assert.IsFalse(second.IsCancellationRequested);
        channel.EndOperation(second);
    }
}
