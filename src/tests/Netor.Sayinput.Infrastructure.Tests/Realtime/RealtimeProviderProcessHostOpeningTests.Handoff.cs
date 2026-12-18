using Netor.Sayinput.Domain.Realtime;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests.Realtime;

/// <summary>AU1：写线程在调用流期间同步阻塞时，按范围撤回必须限时返回，且不补传积压。</summary>
public sealed partial class RealtimeProviderProcessHostOpeningTests
{
    [TestMethod]
    [DataRow(false), DataRow(true)]
    public async Task RevokeOutbound_AudioWriteBlockedSynchronously_ReturnsWithoutWaitingForStream(bool useOverride)
    {
        await StartWithBothKindsAsync();
        var gate = new SyncWriteGate(_stdin, RealtimeFrameType.InputAudio, useOverride);
        Task revoke = Task.CompletedTask;
        try
        {
            if (useOverride) _host.FrameWriteOverride = gate.WriteOverride;
            _stdin.BeforeWrite = gate.Block;
            PushPcm(100);
            await gate.Blocked.Task.WaitAsync(Guard);
            PushPcm(200);
            await SendResultAsync("backlog");

            revoke = Task.Run(() => _host.RevokeOutbound(audio: true, toolResults: false));
            await revoke.WaitAsync(Guard); // 流仍同步阻塞，撤回不得等待交写
            AssertActiveWithDrops(1); // 排队的 200 已丢弃并计数；在写帧不计
        }
        finally
        {
            await gate.ReleaseAsync(revoke);
            _stdin.BeforeWrite = null;
            _host.FrameWriteOverride = null;
        }

        await AssertPcmAsync(100);        // 交接早于撤回：整帧写出，不截断
        await AssertResultAsync("backlog"); // 未撤类型照常；若 200 被写出会先于它出现
        PushPcm(300);
        await SendResultAsync("after");
        await AssertResultAsync("after");
        Assert.AreEqual(1L, _host.DroppedInputCount, "仅排队中的 200 计丢");
        await AssertLiveThenCloseAsync(1);
    }

    [TestMethod]
    [DataRow(false), DataRow(true)]
    public async Task RevokeOutbound_ToolResultWriteBlockedSynchronously_ReturnsWithoutWaitingForStream(bool useOverride)
    {
        await StartWithBothKindsAsync();
        var gate = new SyncWriteGate(_stdin, RealtimeFrameType.ToolResult, useOverride);
        Task revoke = Task.CompletedTask;
        try
        {
            if (useOverride) _host.FrameWriteOverride = gate.WriteOverride;
            _stdin.BeforeWrite = gate.Block;
            await SendResultAsync("writing");
            await gate.Blocked.Task.WaitAsync(Guard);
            await SendResultAsync("queued");
            PushPcm(400);

            revoke = Task.Run(() => _host.RevokeOutbound(audio: false, toolResults: true));
            await revoke.WaitAsync(Guard);
            AssertActiveWithDrops(0);
        }
        finally
        {
            await gate.ReleaseAsync(revoke);
            _stdin.BeforeWrite = null;
            _host.FrameWriteOverride = null;
        }

        await AssertResultAsync("writing");
        await AssertPcmAsync(400);        // queued 若被写出会先于音频出现
        PushPcm(500);
        await AssertPcmAsync(500);
        await AssertLiveThenCloseAsync(0);
    }

    private sealed class SyncWriteGate(ProviderInput stdin, byte held, bool useOverride)
    {
        private readonly ManualResetEventSlim _release = new();
        public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Block(byte type)
        {
            if (type != held) return;
            Blocked.TrySetResult();
            _release.Wait();
            Released.TrySetResult();
        }

        public Task WriteOverride(byte[] frame, CancellationToken ct) => useOverride
            ? WriteAndFlushAsync(frame, ct)
            : Task.CompletedTask;

        private async Task WriteAndFlushAsync(byte[] frame, CancellationToken ct)
        {
            await stdin.WriteAsync(frame, ct);
            await stdin.FlushAsync(ct);
        }

        public async Task ReleaseAsync(Task revoke)
        {
            _release.Set();
            await Released.Task.WaitAsync(Guard);
            await revoke.WaitAsync(Guard);
        }
    }
}
