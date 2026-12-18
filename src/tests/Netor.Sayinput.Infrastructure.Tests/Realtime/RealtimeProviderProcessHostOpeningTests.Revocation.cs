using System.Buffers.Binary;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Domain.Realtime;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests.Realtime;

public sealed partial class RealtimeProviderProcessHostOpeningTests
{
    private const int FrameSamples = RealtimeFrameType.InputPcmBytes / sizeof(short);
    private const int AudioCapacity = 100; // v1 上行 20 ms × 100。
    private const int ControlCapacity = 256; // 04 §5，独立于下行事件容量。

    [TestMethod]
    [DataRow(false), DataRow(true)]
    public async Task RevokeOutbound_BlockedAudio_DropsOnlyUnwrittenWholeFrames(bool revoke)
    {
        await StartWithBothKindsAsync();
        _stdin.HoldWrite(RealtimeFrameType.InputAudio);
        var inFlight = ObserveFlushAsync();
        Task<byte>? next = null;
        long drops = revoke ? 2L : 0L;
        try
        {
            PushPcm(100);
            await AssertPcmAsync(100);
            Assert.IsTrue(_stdin.IsWriteBlocked);
            PushPcm(200, 2 * FrameSamples + FrameSamples / 2);
            await SendResultAsync("queued-before-audio-revoke");
            AssertActiveWithDrops(0);

            // 控制 FIFO 的首项已排好；可选的停送通知只能在它之后。
            if (revoke) next = ObserveFlushAsync(ordinal: 2);
            await RevokeAsync(audio: revoke, toolResults: false);
            AssertActiveWithDrops(drops); // 首次返回即结清积压，不计在写帧和半帧。
            PushPcm(200, FrameSamples / 2);
            await RevokeAsync(audio: revoke, toolResults: false);
            await RevokeAsync(audio: false, toolResults: false);
            PushPcm(300, revoke ? (AudioCapacity + 1) * FrameSamples : FrameSamples);
            await SendResultAsync("after-audio");
            AssertActiveWithDrops(drops);
            Assert.IsTrue(_stdin.IsWriteBlocked, "撤回和再次投递均须先于在途写放行返回");
        }
        finally { _stdin.ReleaseWrite(); }

        Assert.AreEqual(RealtimeFrameType.InputAudio, await inFlight.WaitAsync(Guard));
        await AssertResultAsync("queued-before-audio-revoke");
        if (next is not null) await ConsumeOptionalDisableAsync(next, RealtimeFrameType.ToolResult);
        await AssertResultAsync("after-audio");
        // 控制优先，单看 0x13 不能证明 PCM 已清；对照组两次半帧仍应成帧。
        if (!revoke)
        {
            for (int i = 0; i < 3; i++) await AssertPcmAsync(200);
            await AssertPcmAsync(300);
        }
        else
        {
            PushPcm(350, (AudioCapacity + 1) * FrameSamples);
        }

        await SendResultAsync("after-drain");
        await AssertResultAsync("after-drain");
        await AssertLiveThenCloseAsync(drops);
    }

    [TestMethod]
    [DataRow(false), DataRow(true)]
    public async Task RevokeOutbound_BlockedToolResult_PreservesAudioAndNeverReplays(bool revoke)
    {
        await StartWithBothKindsAsync();
        _stdin.HoldWrite(RealtimeFrameType.ToolResult);
        var inFlight = ObserveFlushAsync();
        try
        {
            await SendResultAsync("writing");
            await AssertResultAsync("writing");
            Assert.IsTrue(_stdin.IsWriteBlocked);
            await SendResultAsync("queued");
            await SendResultAsync("queued-error", success: false);
            PushPcm(400);

            await RevokeAsync(audio: false, toolResults: revoke);
            await SendResultAsync("late");
            await RevokeAsync(audio: false, toolResults: revoke);
            await RevokeAsync(audio: false, toolResults: false);
            await SendResultAsync("late-error", success: false);
            PushPcm(500);
            Assert.IsTrue(_stdin.IsWriteBlocked);
            AssertActiveWithDrops(0);
        }
        finally { _stdin.ReleaseWrite(); }

        Assert.AreEqual(RealtimeFrameType.ToolResult, await inFlight.WaitAsync(Guard));
        if (!revoke)
        {
            await AssertResultAsync("queued");
            await AssertResultAsync("queued-error", success: false);
            await AssertResultAsync("late");
            await AssertResultAsync("late-error", success: false);
        }

        // 所有控制项都在放行前提交；同一写泵写到这两帧时，必已处理完前面的控制项。
        await AssertPcmAsync(400);
        await AssertPcmAsync(500);
        await SendResultAsync("after-drain");
        if (!revoke) await AssertResultAsync("after-drain");
        _host.StopInput();
        await AssertInputStoppedAsync(); // 与最后一次回送同一控制 FIFO。
        await AssertLiveThenCloseAsync(0);
    }

    [TestMethod]
    [DataRow(RealtimeFrameType.InputAudio, false), DataRow(RealtimeFrameType.InputAudio, true)]
    [DataRow(RealtimeFrameType.ToolResult, false), DataRow(RealtimeFrameType.ToolResult, true)]
    public async Task RevokeOutbound_DequeuedBehindInterrupt_RechecksScopeAfterLock(byte type, bool revoke)
    {
        await StartWithBothKindsAsync();
        bool audio = type == RealtimeFrameType.InputAudio;
        var waiting = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<byte>? next = null;
        _stdin.HoldWrite(RealtimeFrameType.InterruptOutput);
        var interrupt = _host.InterruptOutputAsync(CancellationToken.None);
        try
        {
            await _stdin.JsonAsync(RealtimeFrameType.InterruptOutput);
            Assert.IsTrue(_stdin.IsWriteBlocked);
            _host.WriteLockWaitProbe = waiting;
            if (audio) PushPcm(600);
            else await SendResultAsync("waiting");
            Assert.AreEqual(type, await waiting.Task.WaitAsync(Guard), "须已出队且实际未取得写锁");
            Assert.IsFalse(interrupt.IsCompleted);

            if (audio && revoke) next = ObserveFlushAsync();
            await RevokeAsync(audio: audio && revoke, toolResults: !audio && revoke);
            AssertActiveWithDrops(audio && revoke ? 1 : 0);
            if (audio) await SendResultAsync("behind-waiter");
            else PushPcm(700);
            Assert.IsTrue(_stdin.IsWriteBlocked, "待锁期间撤回不得等待打断写完");
        }
        finally
        {
            _host.WriteLockWaitProbe = null;
            _stdin.ReleaseWrite();
        }

        await interrupt.WaitAsync(Guard);
        // 0x14 是直写，不充当屏障。唯一写泵必须先裁决待锁帧，才可能写出另一类帧。
        if (!revoke)
        {
            if (audio) await AssertPcmAsync(600);
            else await AssertResultAsync("waiting");
        }

        if (next is not null) await ConsumeOptionalDisableAsync(next, RealtimeFrameType.ToolResult);
        if (audio) await AssertResultAsync("behind-waiter");
        else await AssertPcmAsync(700);
        await AssertLiveThenCloseAsync(audio && revoke ? 1 : 0, peerCloses: true);
    }

    [TestMethod]
    [DataRow(true, true), DataRow(true, false), DataRow(false, true)]
    public async Task RevokeOutbound_CombinedOrSuccessive_NeitherScopeCanReopen(bool audio, bool tools)
    {
        await StartWithBothKindsAsync();
        _stdin.HoldWrite(RealtimeFrameType.ToolResult);
        var inFlight = ObserveFlushAsync();
        Task<byte> next;
        try
        {
            await SendResultAsync("started");
            await AssertResultAsync("started");
            Assert.IsTrue(_stdin.IsWriteBlocked);
            PushPcm(800);
            await SendResultAsync("backlog");
            next = ObserveFlushAsync();

            await RevokeAsync(audio, tools);
            AssertActiveWithDrops(audio ? 1 : 0);
            if (!audio || !tools) await RevokeAsync(audio: !audio, toolResults: !tools);
            AssertActiveWithDrops(1);
            await RevokeAsync(audio: false, toolResults: false);
            PushPcm(900, (AudioCapacity + 1) * FrameSamples);
            await SendBurstAsync(ControlCapacity + 1);
            AssertActiveWithDrops(1);
            Assert.IsTrue(_stdin.IsWriteBlocked);
        }
        finally { _stdin.ReleaseWrite(); }

        Assert.AreEqual(RealtimeFrameType.ToolResult, await inFlight.WaitAsync(Guard));
        await AssertLiveThenCloseAsync(1, next);
    }

    [TestMethod]
    [DataRow(false), DataRow(true)]
    public async Task RevokeOutbound_FullToolQueue_OptionalDisableDoesNotTriggerOverload(bool toolsFirst)
    {
        await StartWithBothKindsAsync();
        _stdin.HoldWrite(RealtimeFrameType.InputAudio);
        Task<byte> next;
        Task hangUp;
        try
        {
            PushPcm(850);
            await AssertPcmAsync(850);
            Assert.IsTrue(_stdin.IsWriteBlocked);
            await SendBurstAsync(ControlCapacity);
            AssertActiveWithDrops(0);
            next = ObserveFlushAsync();
            if (toolsFirst) await RevokeAsync(audio: false, toolResults: true);
            await RevokeAsync(audio: true, toolResults: !toolsFirst);
            await SendResultAsync("late");
            AssertActiveWithDrops(0);

            var armed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _clock.ScheduleProbe = (Options.HangUpTimeout, armed);
            hangUp = _host.HangUpAsync(CancellationToken.None);
            await armed.Task.WaitAsync(Guard);
            AssertActiveWithDrops(0);
            Assert.IsFalse(hangUp.IsCompleted, "撤回后挂断不得因控制队满提前结束");
            Assert.IsTrue(_stdin.IsWriteBlocked);
            Assert.IsFalse(_stdin.HasMoreWrites || _stdin.CloseFlushed.Task.IsCompleted, "控制帧不得越过在途音频");
        }
        finally { _clock.ScheduleProbe = null; _stdin.ReleaseWrite(); }

        await ConsumeOptionalDisableAsync(next, RealtimeFrameType.SessionClose);
        await _stdin.CloseFlushed.Task.WaitAsync(Guard);
        Assert.IsFalse(hangUp.IsCompleted, "写出 Close 不能代替真实 Closed");
        await AssertCloseAsync("hangUp", "shutdown");
        await hangUp.WaitAsync(Guard);
        // DisposeAsync 会立即返回，不构成屏障；必须等真实写泵退出后再核对完整上行记录。
        await _host.WritePumpCompletion.WaitAsync(Guard);
        Assert.IsFalse(_stdin.HasMoreWrites, "不得重发 Close 或补传工具结果");
        Assert.AreEqual((0L, 0L), (_host.WriteFailureCount, _host.DroppedInputCount));
    }

    [TestMethod]
    [DataRow(false), DataRow(true)]
    public async Task RevokeOutbound_ToolBurstBehindAudio_OnlyAuthorizedResultsConsumeControlSlots(bool revoke)
    {
        await StartWithBothKindsAsync();
        _stdin.HoldWrite(RealtimeFrameType.InputAudio);
        try
        {
            PushPcm(1000);
            await AssertPcmAsync(1000);
            Assert.IsTrue(_stdin.IsWriteBlocked);
            await RevokeAsync(audio: false, toolResults: revoke);
            await SendBurstAsync(ControlCapacity);
            AssertActiveWithDrops(0);
            await SendResultAsync("overflow");
            Assert.IsTrue(_stdin.IsWriteBlocked, "第 257 项提交前后不能腾出控制槽");
            if (!revoke)
            {
                var terminal = await _host.ReadAsync(CancellationToken.None).SingleAsync().AsTask().WaitAsync(Guard);
                Assert.IsTrue(terminal is RealtimeFailedEvent { SessionId: SessionId, Code: "Overloaded", Fatal: true });
                Assert.IsTrue(_host.BusinessRevoked.IsCancellationRequested);
                Assert.IsFalse(_host.IsStarted);
                AssertDrops();
                return;
            }

            AssertActiveWithDrops(0);
            PushPcm(1100);
        }
        finally { _stdin.ReleaseWrite(); }

        await AssertPcmAsync(1100);
        _host.StopInput();
        await AssertInputStoppedAsync();
        await AssertLiveThenCloseAsync(0);
    }

    [TestMethod]
    public async Task StopInput_WithoutRevocation_StillWritesToolResult()
    {
        await StartWithBothKindsAsync();
        _host.StopInput();
        await AssertInputStoppedAsync();
        _host.StopInput();
        PushPcm(1200, (AudioCapacity + 1) * FrameSamples);
        await SendResultAsync("mic-off");

        await AssertResultAsync("mic-off");
        await AssertLiveThenCloseAsync(0);
    }

    private async Task StartWithBothKindsAsync()
    {
        await OpenAsync();
        await ActivateAsync();
        PushPcm(50);
        await AssertPcmAsync(50);
        await SendResultAsync("live");
        await AssertResultAsync("live");
        AssertActiveWithDrops(0);
    }
    private Task RevokeAsync(bool audio, bool toolResults) =>
        Task.Run(() => _host.RevokeOutbound(audio, toolResults)).WaitAsync(Guard);
    private void PushPcm(short marker, int samples = FrameSamples) =>
        _host.PushInput(Enumerable.Repeat(marker / (float)short.MaxValue, samples).ToArray(), 16000);

    private async Task AssertPcmAsync(short marker)
    {
        var payload = await _stdin.PayloadAsync(RealtimeFrameType.InputAudio);
        Assert.AreEqual(RealtimeFrameParseResult.Success,
            RealtimeFrameCodec.TryParseAudioFrame(RealtimeFrameType.InputAudio, payload.Span, out var frame, out _));
        Assert.AreEqual(SessionId, frame.SessionId);
        Assert.AreEqual(RealtimeFrameType.InputPcmBytes, frame.PcmLength);
        for (int i = frame.PcmOffset; i < payload.Length; i += sizeof(short))
        {
            Assert.AreEqual(marker, BinaryPrimitives.ReadInt16LittleEndian(payload.Span[i..]), "PCM 重发或乱序");
        }
    }

    private Task SendResultAsync(string id, bool success = true) =>
        _host.SendToolResultAsync(new AssistantToolResult(SessionId, "r00000001", id, success,
            success ? "{}" : null, success ? null : "synthetic"), CancellationToken.None).WaitAsync(Guard);
    private Task SendBurstAsync(int count) => Task.Run(async () =>
    {
        for (int i = 0; i < count; i++) await SendResultAsync($"burst-{i}");
    }).WaitAsync(Guard);

    private async Task AssertResultAsync(string id, bool success = true)
    {
        var result = await _stdin.JsonAsync(RealtimeFrameType.ToolResult);
        Assert.AreEqual("r00000001", result.GetProperty("responseId").GetString());
        Assert.AreEqual(id, result.GetProperty("callId").GetString(), "工具结果重发或乱序");
        Assert.AreEqual(success, result.GetProperty("success").GetBoolean());
        if (success) Assert.AreEqual("{}", result.GetProperty("output").GetString());
        else Assert.AreEqual("synthetic", result.GetProperty("error").GetProperty("message").GetString());
    }

    // 写锁内按序转交每帧，旁听指定帧的真实刷新。所有帧仍须从 ProviderInput 逐条核对。
    private Task<byte> ObserveFlushAsync(int ordinal = 1)
    {
        var flushed = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        _host.FrameWriteOverride = async (frame, ct) =>
        {
            bool selected = --ordinal == 0;
            if (selected) _host.FrameWriteOverride = null;
            await _stdin.WriteAsync(frame, ct);
            await _stdin.FlushAsync(ct);
            if (selected) flushed.TrySetResult(frame[0]);
        };
        return flushed.Task;
    }

    private async Task ConsumeOptionalDisableAsync(Task<byte> next, byte barrier)
    {
        byte type = await next.WaitAsync(Guard);
        if (type == RealtimeFrameType.InputState) await AssertInputStoppedAsync();
        else Assert.AreEqual(barrier, type, "撤回后只允许一次可选的 0x12(false) 和预期后继帧");
        // 不回送任何应答；调用方仍须从同一 stdin 读到指定屏障，第二条 0x12 也会失败。
    }

    private void AssertActiveWithDrops(long drops)
    {
        Assert.IsTrue(_host.IsStarted, "按范围撤回不得自动收尾或触发过载");
        Assert.IsFalse(_host.BusinessRevoked.IsCancellationRequested);
        Assert.AreEqual(0L, _host.WriteFailureCount);
        Assert.AreEqual(drops, _host.DroppedInputCount);
        AssertDrops();
    }

    private async Task AssertLiveThenCloseAsync(long drops, Task<byte>? next = null, bool peerCloses = false)
    {
        // 在任何本地挂断或对端终帧之前，先越过挂断预算并让读泵实际交付终稿。
        await AdvanceAsync(Options.HangUpTimeout + Tick);
        await _stdout.ProcessAsync(FinalCaption(2));
        AssertActiveWithDrops(drops);
        await using var events = _host.ReadAsync(CancellationToken.None).GetAsyncEnumerator();
        Assert.IsTrue(await events.MoveNextAsync().AsTask().WaitAsync(Guard));
        Assert.IsTrue(events.Current is RealtimeCaptionEvent { SessionId: SessionId,
            Caption: { ResponseId: "r00000002", TurnId: "t00000002", Text: "final-2", IsFinal: true } });

        Assert.IsFalse(_stdin.CloseFlushed.Task.IsCompleted, "未请求挂断时不能自行发出 Close");
        Task hangUp = Task.CompletedTask;
        if (!peerCloses)
        {
            hangUp = _host.HangUpAsync(CancellationToken.None);
            // 两类均撤回时，0x15 是排在所有 0x13 后面的控制 FIFO 屏障；PCM 丢数在放行前已核实。
            if (next is not null) await ConsumeOptionalDisableAsync(next, RealtimeFrameType.SessionClose);
            var close = await _stdin.JsonAsync(RealtimeFrameType.SessionClose);
            Assert.AreEqual("hangUp", close.GetProperty("reason").GetString());
            await _stdin.CloseFlushed.Task.WaitAsync(Guard);
            Assert.IsFalse(hangUp.IsCompleted, "写出 Close 不能代替真实 Closed");
        }

        _stdout.Send(Closed("shutdown"));
        Assert.IsTrue(await events.MoveNextAsync().AsTask().WaitAsync(Guard));
        Assert.AreEqual<RealtimeEvent>(new RealtimeClosedEvent(SessionId, "shutdown"), events.Current);
        Assert.IsFalse(await events.MoveNextAsync().AsTask().WaitAsync(Guard), "不得追加失败或重复终帧");
        await hangUp.WaitAsync(Guard);
        // 读端结束与挂断返回都可能早于写泵退出；此时才核对不再有迟到的上行帧。
        await _host.WritePumpCompletion.WaitAsync(Guard);
        Assert.IsFalse(_stdin.HasMoreWrites, "写泵退出后不得补传已撤回帧或重复 Close");
        if (peerCloses) Assert.IsFalse(_stdin.CloseFlushed.Task.IsCompleted, "对端主动关闭不应引发本地挂断");
        Assert.IsFalse(_host.IsStarted);
        Assert.IsTrue(_host.BusinessRevoked.IsCancellationRequested);
        Assert.AreEqual(0L, _host.WriteFailureCount);
        Assert.AreEqual(drops, _host.DroppedInputCount);
        AssertDrops(7, 11);
    }
}
