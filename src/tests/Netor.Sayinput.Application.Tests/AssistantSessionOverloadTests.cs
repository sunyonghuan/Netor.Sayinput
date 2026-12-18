using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tests.Services;
using Netor.Sayinput.Application.Tests.Tools;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests;

/// <summary>通过真实工具调度器和假会话区分业务撤权、过载终结与正常挂断。</summary>
[TestClass]
public sealed class AssistantSessionOverloadTests
{
    private const string ResponseId = "r00000001";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HangUpTimeout = TimeSpan.FromSeconds(30);

    [TestMethod]
    public async Task Revoke_InFlightAndQueuedTools_DrainsFinalAndClosesLocallyOnce()
    {
        using var revoked = new CancellationTokenSource();
        var session = new ObservedSession(revoked.Token);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<AiToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tool = new ProbeTool(ct =>
        {
            started.TrySetResult(ct);
            // 故意不因取消而返回：读端不能等工具结束才消费终稿。
            return finish.Task;
        });
        var o = Create(tool);
        var final = new AssistantCaption("s1", ResponseId, "t00000001", "final", true, DateTimeOffset.UnixEpoch);
        var captions = new ConcurrentQueue<AssistantCaption>();
        var delivered = Signal();
        var stopped = Signal();
        int stopCount = 0;
        o.OnCaption = caption =>
        {
            captions.Enqueue(caption);
            delivered.TrySetResult();
            return Task.CompletedTask;
        };
        o.OnStopped = () =>
        {
            Interlocked.Increment(ref stopCount);
            stopped.TrySetResult();
            return Task.CompletedTask;
        };

        try
        {
            await StartAsync(o, session, "s1");
            session.Inner.Inject(Call("s1", "running"));
            var inFlight = await started.Task.WaitAsync(Guard);
            Assert.IsFalse(inFlight.IsCancellationRequested);

            // 不同 CallId 排除调度器去重；同一读流上的终稿标记排队调用已被读过。
            session.Inner.Inject(Call("s1", "queued"));
            session.Inner.Inject(new RealtimeCaptionEvent("s1", final));
            revoked.Cancel();
            await delivered.Task.WaitAsync(Guard);

            Assert.IsTrue(inFlight.IsCancellationRequested, "尚未注入终结事件，在途工具就应收到撤权取消");
            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(0, session.Inner.DisposeCount);
            Assert.IsFalse(stopped.Task.IsCompleted);

            // 不提供 Closed，也不主动停止；等待本地释放完成，超时只作为死锁保护。
            var terminal = new RealtimeFailedEvent("s1", "Overloaded", "busy", Fatal: true);
            session.Inner.Inject(terminal);
            await stopped.Task.WaitAsync(Guard);
            Assert.AreEqual(AssistantCallState.Idle, o.State);
            Assert.AreEqual(1, session.Inner.DisposeCount);
            Assert.IsTrue(session.ReaderExitedAtDispose, "释放宿主前必须退出读取枚举，避免等待自身");

            await o.HandleRealtimeEventAsync(terminal, CancellationToken.None).WaitAsync(Guard);
            await o.StopAsync().WaitAsync(Guard);
            CollectionAssert.AreEqual(new[] { final }, captions.ToArray());
            CollectionAssert.AreEqual(new[] { "running" }, tool.Calls.ToArray());
            Assert.HasCount(0, session.Replies);
            Assert.AreEqual(0, session.Inner.HangUpCount);
            Assert.AreEqual(1, session.Inner.DisposeCount);
            Assert.AreEqual(1, Volatile.Read(ref stopCount));
            Assert.AreEqual(1, session.TokenReads);
        }
        finally
        {
            finish.TrySetResult(AiToolResult.Ok("{}"));
            await o.DisposeAsync().AsTask().WaitAsync(Guard);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Revoke_ImmediatelyBeforeSuccessfulReturn_SuppressesToolResult(bool useCallback)
    {
        using var revoked = new CancellationTokenSource();
        var session = new ObservedSession(revoked.Token);
        var tool = new ProbeTool(_ =>
        {
            // 同步撤权再返回成功，确保断言时已走完结果处理，而非只等到了外层取消。
            revoked.Cancel();
            return Task.FromResult(AiToolResult.Ok("{}"));
        });
        var o = Create(tool);
        if (useCallback)
        {
            o.OnToolResult = result => session.SendToolResultAsync(result, CancellationToken.None);
        }

        try
        {
            await StartAsync(o, session, "s1");
            await o.HandleRealtimeEventAsync(Call("s1", "late"), CancellationToken.None).WaitAsync(Guard);

            CollectionAssert.AreEqual(new[] { "late" }, tool.Calls.ToArray());
            Assert.IsTrue(revoked.IsCancellationRequested);
            Assert.HasCount(0, session.Replies, "撤权后即使工具返回成功，也不能尝试回送");
            Assert.AreEqual(AssistantCallState.Active, o.State);
        }
        finally
        {
            await o.DisposeAsync().AsTask().WaitAsync(Guard);
        }
    }

    [TestMethod]
    [DataRow("Overloaded", false)]
    [DataRow("2001", true)]
    public async Task Fail_WithoutFatalOverload_RemainsFailedUntilClosed(string code, bool fatal)
    {
        var session = new ObservedSession(CancellationToken.None);
        var o = Create();
        try
        {
            await StartAsync(o, session, "s1");
            await o.HandleRealtimeEventAsync(new RealtimeFailedEvent("s1", code, "busy", fatal),
                CancellationToken.None).WaitAsync(Guard);

            Assert.AreEqual(AssistantCallState.Failed, o.State);
            Assert.AreEqual(0, session.Inner.DisposeCount);
            await o.HandleRealtimeEventAsync(new RealtimeClosedEvent("s1", "closed"),
                CancellationToken.None).WaitAsync(Guard);
            Assert.AreEqual(AssistantCallState.Idle, o.State);
            Assert.AreEqual(1, session.Inner.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync().AsTask().WaitAsync(Guard);
        }
    }

    [TestMethod]
    public async Task InterruptOutput_ExplicitCancel_KeepsInputOpen()
    {
        var session = new ObservedSession(CancellationToken.None);
        var inputStops = new ConcurrentQueue<IRealtimeConversationSession>();
        var o = Create(stopInput: inputStops.Enqueue);
        try
        {
            await StartAsync(o, session, "s1");
            // 0x14 由宿主发送；编排器收到的是对应的 0x94 explicitCancel，不是会话挂断。
            await o.HandleRealtimeEventAsync(
                new RealtimeOutputInterruptedEvent("s1", ResponseId, "t00000001", "explicitCancel"),
                CancellationToken.None).WaitAsync(Guard);
            Assert.AreEqual(AssistantCallState.Interrupting, o.State);
            o.AcceptInput([0.25f], 16000);
            Assert.AreEqual(1, session.Inner.PushCount, "打断期间仍须转发插话首音");

            await o.HandleRealtimeEventAsync(new RealtimeResponseDoneEvent("s1", ResponseId, "cancelled"),
                CancellationToken.None).WaitAsync(Guard);
            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.HasCount(0, inputStops, "打断及其收尾均不得触发 stopInput");
            Assert.AreEqual(0, session.Inner.InterruptCount, "收到 0x94 不得回发 0x14");
            Assert.AreEqual(0, session.Inner.HangUpCount);
        }
        finally
        {
            await o.DisposeAsync().AsTask().WaitAsync(Guard);
        }
    }

    [TestMethod]
    public async Task HangUp_AfterRevokedSession_UsesNewTokenAndRepliesBeforeClosed()
    {
        using var old = new CancellationTokenSource();
        using var current = new CancellationTokenSource();
        var first = new ObservedSession(old.Token);
        var finishReply = Signal();
        var second = new ObservedSession(current.Token) { ReplyCompletion = finishReply.Task };
        var repliedAtHangUp = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = Signal();
        second.Inner.HangUpBehavior = _ =>
        {
            // 在调用入口取快照，避免测试线程放行回送后再检查而漏掉抢跑。
            repliedAtHangUp.TrySetResult(second.ReplyEntered.Task.IsCompletedSuccessfully &&
                second.ReplyCompletion.IsCompletedSuccessfully);
            return Task.CompletedTask;
        };
        var inputStops = new ConcurrentQueue<(IRealtimeConversationSession Session, bool BeforeReply)>();
        var o = Create(stopInput: session => inputStops.Enqueue((session, second.Replies.IsEmpty)));
        try
        {
            await StartAsync(o, first, "s1");
            old.Cancel();
            await o.StopAsync().WaitAsync(Guard);
            o.OnStopped = () => { stopped.TrySetResult(); return Task.CompletedTask; };
            await StartAsync(o, second, "s2");
            Assert.HasCount(0, inputStops, "挂断获准前不能停送");

            second.Inner.Inject(new RealtimeFailedEvent("s1", "Overloaded", "stale", Fatal: true));
            second.Inner.Inject(Call("s2", "end", "hang_up"));
            // 挂断先到也立即判错；只有回送进入且仍被门闩阻塞时才允许放行。
            await Task.WhenAny(second.ReplyEntered.Task, repliedAtHangUp.Task).WaitAsync(Guard);
            Assert.IsTrue(second.ReplyEntered.Task.IsCompletedSuccessfully, "HangUpAsync 早于 ToolResult 回送入口");
            Assert.HasCount(1, inputStops, "进入 ToolResult 回送时须已停送一次");
            var stop = inputStops.Single();
            Assert.AreSame(second, stop.Session, "停送必须作用于发起挂断的原会话");
            Assert.IsTrue(stop.BeforeReply, "停送必须早于 ToolResult 回送入口");
            o.HandleHangUpRequested(new AssistantHangUpRequested("s2", ResponseId, "end"));
            Assert.AreEqual(0, second.Inner.HangUpCount, "ToolResult 回送尚未完成，不得调用 HangUpAsync");
            finishReply.SetResult();
            Assert.IsTrue(await repliedAtHangUp.Task.WaitAsync(Guard), "调用 HangUpAsync 时 ToolResult 必须已回送完成");

            Assert.AreEqual(1, first.TokenReads);
            Assert.AreEqual(1, second.TokenReads);
            Assert.AreEqual(AssistantCallState.HangingUp, o.State);
            Assert.AreEqual(0, second.Inner.DisposeCount);
            Assert.IsFalse(stopped.Task.IsCompleted);
            Assert.HasCount(0, first.Replies);
            var reply = second.Replies.Single();
            Assert.IsTrue(reply.Success);
            Assert.AreEqual("s2", reply.SessionId);
            Assert.AreEqual(ResponseId, reply.ResponseId);
            Assert.AreEqual("end", reply.CallId);

            second.Inner.Inject(new RealtimeClosedEvent("s2", "completed"));
            await stopped.Task.WaitAsync(Guard);
            Assert.AreEqual(AssistantCallState.Idle, o.State);
            Assert.HasCount(1, inputStops, "重复挂断信号和 Closed 均不得再次停送");
            Assert.HasCount(1, second.Replies);
            Assert.AreEqual(1, second.Inner.HangUpCount);
            Assert.AreEqual(1, second.Inner.DisposeCount);
        }
        finally
        {
            finishReply.TrySetResult();
            await o.DisposeAsync().AsTask().WaitAsync(Guard);
        }
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static AssistantSessionOrchestrator Create(params IAiTool[] tools) => Create(stopInput: null, tools);

    private static AssistantSessionOrchestrator Create(
        Action<IRealtimeConversationSession>? stopInput, params IAiTool[] tools)
    {
        AssistantSessionOrchestrator? o = null;
        var hangUp = new HangUpTool(signal => o!.HandleHangUpRequested(signal));
        var registry = new AiToolRegistry([new StaticToolProvider(hangUp), new StaticToolProvider(tools)]);
        o = new AssistantSessionOrchestrator(new AssistantCallStateMachine(), new AiToolDispatcher(registry),
            hangUp, hangUpTimeout: HangUpTimeout,
            getBusinessRevoked: session => ((ObservedSession)session).GetBusinessRevoked(),
            stopInput: stopInput);
        return o;
    }

    private static async Task StartAsync(AssistantSessionOrchestrator o, ObservedSession session, string id)
    {
        var options = new RealtimeSessionOptions("fake", "fake-model", "fake-voice", [], HangUpTimeout);
        Assert.IsTrue(await o.StartAssistantAsync(id, options, session, CancellationToken.None).WaitAsync(Guard));
    }

    private static RealtimeToolCallEvent Call(string id, string callId, string name = ProbeTool.Name) =>
        new(id, new AssistantToolCall(id, ResponseId, callId, name, "{}"));

    private sealed class ProbeTool(Func<CancellationToken, Task<AiToolResult>> execute) : IAiTool
    {
        public const string Name = "probe";
        public AiToolDescriptor Descriptor { get; } = new(Name, "Probe", "{\"type\":\"object\"}");
        public ConcurrentQueue<string> Calls { get; } = new();

        public ValueTask<AiToolResult> InvokeAsync(
            AiToolCallContext context, ReadOnlyMemory<byte> argumentsUtf8, CancellationToken cancellationToken)
        {
            Calls.Enqueue(context.CallId);
            return new ValueTask<AiToolResult>(execute(cancellationToken));
        }
    }

    /// <summary>复用现有假会话的事件队列与计数，额外观察读端退出顺序和回送尝试。</summary>
    private sealed class ObservedSession(CancellationToken businessRevoked)
        : IRealtimeConversationSession, ISupportsToolResult
    {
        private int _tokenReads;
        private volatile bool _readerExited;

        public FakeRealtimeSession Inner { get; } = new();
        public ConcurrentQueue<AssistantToolResult> Replies { get; } = new();
        public TaskCompletionSource ReplyEntered { get; } = Signal();
        public Task ReplyCompletion { get; init; } = Task.CompletedTask;
        public int TokenReads => Volatile.Read(ref _tokenReads);
        public bool ReaderExitedAtDispose { get; private set; }
        public bool IsStarted => Inner.IsStarted;
        public AssistantAudioDirection Direction => Inner.Direction;

        public CancellationToken GetBusinessRevoked()
        {
            Interlocked.Increment(ref _tokenReads);
            return businessRevoked;
        }

        public Task StartAsync(RealtimeSessionOptions options, CancellationToken ct) => Inner.StartAsync(options, ct);
        public void PushInput(ReadOnlySpan<float> samples, int sampleRate) => Inner.PushInput(samples, sampleRate);
        public Task InterruptOutputAsync(CancellationToken ct) => Inner.InterruptOutputAsync(ct);
        public Task HangUpAsync(CancellationToken ct) => Inner.HangUpAsync(ct);

        public async IAsyncEnumerable<RealtimeEvent> ReadAsync([EnumeratorCancellation] CancellationToken ct)
        {
            try
            {
                await foreach (var evt in Inner.ReadAsync(ct))
                {
                    yield return evt;
                }
            }
            finally
            {
                _readerExited = true;
            }
        }

        public Task SendToolResultAsync(AssistantToolResult result, CancellationToken ct)
        {
            // 即使传入已取消的令牌也记账，避免掩盖不该发生的回送尝试。
            Replies.Enqueue(result);
            ReplyEntered.TrySetResult();
            return ReplyCompletion;
        }

        public ValueTask DisposeAsync()
        {
            ReaderExitedAtDispose = _readerExited;
            return Inner.DisposeAsync();
        }
    }
}
