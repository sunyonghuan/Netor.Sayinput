namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

[TestClass]
public sealed class InputLedgerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SealDuringRegistration_CountsFailureExactlyOnce(bool synchronousThrow)
    {
        var ledger = CreateLedger();
        var started = new TaskCompletionSource<Task<long?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var observation = AppendChunk(ledger, _ =>
        {
            started.SetResult(ledger.TrySealAsync());
            if (!release.Wait(Timeout))
            {
                return Task.CompletedTask; // 超时不能被误判为预期的发送失败。
            }

            return synchronousThrow ? throw new IOException() : Task.FromException(new IOException());
        });

        Task<long?> seal;
        try
        {
            seal = await started.Task.WaitAsync(Timeout);
            Assert.IsFalse(seal.IsCompleted);
            Assert.IsNull(await ledger.TrySealAsync().WaitAsync(Timeout));
        }
        finally
        {
            release.Set();
        }

        Assert.AreEqual<long?>(5L, await seal.WaitAsync(Timeout));
        await observation.WaitAsync(Timeout);
        Assert.IsNull(await ledger.TrySealAsync());
    }

    [TestMethod]
    public async Task Seal_DrainsQueuedChunkWithoutWaitingForNetwork()
    {
        var ledger = CreateLedger();
        var network = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var first = AppendChunk(ledger, _ =>
        {
            entered.SetResult();
            return release.Wait(Timeout) ? network.Task : Task.FromException(new IOException());
        });
        await entered.Task.WaitAsync(Timeout);
        var second = AppendChunk(ledger, _ => Task.FromException(new IOException()));
        var seal = ledger.TrySealAsync();
        release.Set();
        Assert.AreEqual<long?>(5L, await seal.WaitAsync(Timeout));
        await second.WaitAsync(Timeout);
        Assert.IsFalse(first.IsCompleted);
        network.SetException(new IOException());
        await first.WaitAsync(Timeout);
        Assert.IsNull(await ledger.TrySealAsync());
    }

    [TestMethod]
    public async Task SynchronousThrow_CountsOneChunkPlusResidual()
    {
        var ledger = CreateLedger();
        await AppendChunk(ledger, _ => throw new IOException());

        AppendResidual(ledger, 2);
        var dropped = await ledger.TrySealAsync().WaitAsync(Timeout);
        Assert.AreEqual<long?>(7L, dropped);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    public async Task AsyncFailure_CountsFiveFramesPlusResidual(int residual)
    {
        var ledger = CreateLedger();
        var send = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observation = AppendChunk(ledger, _ =>
        {
            entered.SetResult();
            return send.Task;
        });
        await entered.Task.WaitAsync(Timeout);
        Assert.IsFalse(observation.IsCompleted);
        send.SetException(new IOException());
        await observation.WaitAsync(Timeout);

        AppendResidual(ledger, residual);
        var dropped = await ledger.TrySealAsync().WaitAsync(Timeout);
        Assert.AreEqual<long?>(5L + residual, dropped);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SuccessOrCancellation_CountsOnlyResidual(bool cancel)
    {
        var ledger = CreateLedger();
        var send = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observation = AppendChunk(ledger, _ =>
        {
            entered.SetResult();
            return send.Task;
        });
        await entered.Task.WaitAsync(Timeout);
        Assert.IsFalse(observation.IsCompleted);
        if (cancel)
        {
            send.SetCanceled();
        }
        else
        {
            send.SetResult();
        }
        await observation.WaitAsync(Timeout);

        AppendResidual(ledger, 3);
        var dropped = await ledger.TrySealAsync().WaitAsync(Timeout);
        Assert.AreEqual<long?>(3L, dropped);
    }

    [TestMethod]
    public async Task LateFailure_DoesNotAffectReopenedSessionWithSameId()
    {
        var previous = CreateLedger();
        var send = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observation = AppendChunk(previous, chunk =>
        {
            entered.SetResult(chunk.Length);
            return send.Task;
        });
        Assert.AreEqual(3200, await entered.Task.WaitAsync(Timeout));
        Assert.IsFalse(observation.IsCompleted);
        AppendResidual(previous, 1);
        var first = await previous.TrySealAsync().WaitAsync(Timeout);
        Assert.AreEqual<long?>(1L, first);
        previous.Complete();

        var current = CreateLedger();
        await AppendChunk(current, _ => Task.CompletedTask);
        send.SetException(new IOException());
        await observation.WaitAsync(Timeout);

        Assert.IsNull(await previous.TrySealAsync());
        AppendResidual(current, 4);
        var second = await current.TrySealAsync().WaitAsync(Timeout);
        Assert.AreEqual<long?>(4L, second);
    }

    [TestMethod]
    public async Task RepeatedSeal_DoesNotReportFailureOrResidualTwice()
    {
        var ledger = CreateLedger();
        await AppendChunk(ledger, _ => Task.FromException(new IOException()));
        AppendResidual(ledger, 1);
        var first = await ledger.TrySealAsync().WaitAsync(Timeout);
        Assert.AreEqual<long?>(6L, first);
        Assert.IsFalse(ledger.IsOpen);
        Assert.IsNull(await ledger.TrySealAsync());
    }

    private static RealtimeSession.InputLedger CreateLedger() => new("same-session");

    private static Task AppendChunk(RealtimeSession.InputLedger ledger, Func<byte[], Task> send)
    {
        AppendResidual(ledger, 4);
        var observation = ledger.Append(new byte[640], send);
        Assert.IsNotNull(observation);
        return observation;
    }

    private static void AppendResidual(RealtimeSession.InputLedger ledger, int count)
    {
        var frame = new byte[640];
        for (int i = 0; i < count; i++)
        {
            Assert.IsNull(ledger.Append(frame, _ => Task.CompletedTask));
        }
    }
}
