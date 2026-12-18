using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.Services;

[TestClass]
public sealed class AssistantStopRecoveryTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    [TestMethod]
    public async Task StopAsync_WhileConnecting_ReturnsToIdleAndRejectsLateConnectionAfterRestart()
    {
        await using var o = Create();
        var first = new FakeRealtimeSession();
        var next = new FakeRealtimeSession();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.StartBehavior = _ =>
        {
            entered.TrySetResult();
            return connected.Task;
        };

        var pending = StartAsync(o, "s1", first);
        try
        {
            await entered.Task.WaitAsync(Guard);
            Assert.AreEqual(AssistantCallState.Connecting, o.State);
            await StopAndRestartAsync(o, first, next);
        }
        finally
        {
            // 模拟旧建连忽略停止，直到新一代已激活才返回成功。
            connected.TrySetResult();
        }

        Assert.IsFalse(await pending.WaitAsync(Guard), "迟到的建连结果不能使旧会话启动成功");
        AssertOnlyNewSessionActive(o, first, next);
    }

    [TestMethod]
    public async Task StopAsync_WhileInterrupting_ReturnsToIdleAndAllowsRestartWithoutResponseDone()
    {
        await using var o = Create();
        var first = new FakeRealtimeSession();
        var next = new FakeRealtimeSession();
        Assert.IsTrue(await StartAsync(o, "s1", first).WaitAsync(Guard));
        await o.HandleRealtimeEventAsync(new RealtimeOutputInterruptedEvent("s1", "r1", "t1", "user_speech"),
            CancellationToken.None).WaitAsync(Guard);
        Assert.AreEqual(AssistantCallState.Interrupting, o.State);

        await StopAndRestartAsync(o, first, next);
        AssertOnlyNewSessionActive(o, first, next);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Retry_AfterFailed_ReleasesOldBindingOnceAndIgnoresStaleStop(bool failDuringStart)
    {
        await using var o = Create();
        var first = new FakeRealtimeSession();
        var next = new FakeRealtimeSession();
        int stopped = 0;
        o.OnStopped = () =>
        {
            Interlocked.Increment(ref stopped);
            return Task.CompletedTask;
        };

        if (failDuringStart)
        {
            first.StartBehavior = _ => Task.FromException(new InvalidOperationException("connect failed"));
            Assert.IsFalse(await StartAsync(o, "s1", first).WaitAsync(Guard));
        }
        else
        {
            Assert.IsTrue(await StartAsync(o, "s1", first).WaitAsync(Guard));
            await o.HandleRealtimeEventAsync(new RealtimeFailedEvent("s1", "2001", "failed", Fatal: false),
                CancellationToken.None).WaitAsync(Guard);
        }

        Assert.AreEqual(AssistantCallState.Failed, o.State);
        Assert.AreEqual(0, first.DisposeCount, "尚未收尾，失败会话应保留原绑定");
        Assert.IsTrue(await StartAsync(o, "s2", next).WaitAsync(Guard));
        Assert.AreEqual(1, first.DisposeCount, "重试必须主动释放旧绑定，不能等待旧 Closed");
        Assert.AreEqual(1, Volatile.Read(ref stopped));

        // 唤醒入口的失败清理和旧会话终帧都可能迟于重试。
        await o.StopIfCurrentAsync(first).WaitAsync(Guard);
        await o.HandleRealtimeEventAsync(new RealtimeClosedEvent("s1", "failed"),
            CancellationToken.None).WaitAsync(Guard);
        AssertOnlyNewSessionActive(o, first, next);
        Assert.AreEqual(1, Volatile.Read(ref stopped), "迟到收尾不得重复通知停止");

        await o.StopAsync().WaitAsync(Guard);
        Assert.AreEqual(1, first.DisposeCount);
        Assert.AreEqual(1, next.DisposeCount, "新一代应可独立释放");
        Assert.AreEqual(2, Volatile.Read(ref stopped));
    }

    [TestMethod]
    public async Task Retry_AfterFailedWithOldIdleLoopStillRunning_AutoHangsUpNewSessionOnce()
    {
        using var resume = new ManualResetEventSlim(false);
        var idle = new IdleTimeoutGate(resume);
        await using var o = Create(idle);
        o.ConfigureIdleHangUp(TimeSpan.FromMilliseconds(1), speechActivity: null);
        var first = new FakeRealtimeSession();
        var next = new FakeRealtimeSession();
        var hungUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        next.HangUpBehavior = _ =>
        {
            hungUp.TrySetResult();
            return Task.CompletedTask;
        };

        try
        {
            Assert.IsTrue(await StartAsync(o, "s1", first).WaitAsync(Guard));
            // 旧循环已判定空闲，但还没派发挂断，也没执行 finally。
            await idle.OldTimeout.Task.WaitAsync(Guard);
            await o.HandleRealtimeEventAsync(new RealtimeFailedEvent("s1", "2001", "failed", Fatal: false),
                CancellationToken.None).WaitAsync(Guard);
            Assert.AreEqual(AssistantCallState.Failed, o.State);

            Assert.IsTrue(await StartAsync(o, "s2", next).WaitAsync(Guard));
            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(1, first.DisposeCount);
            Assert.AreEqual(0, next.HangUpCount);
        }
        finally
        {
            resume.Set();
        }

        Assert.IsTrue(await idle.OldResumed.Task.WaitAsync(Guard), "旧循环应等到重试激活后才继续");
        Assert.IsTrue(await idle.NewTimeout.Task.WaitAsync(Guard), "新会话应独立触发空闲超时");
        await hungUp.Task.WaitAsync(Guard);
        Assert.AreEqual(AssistantCallState.HangingUp, o.State);

        await o.HandleRealtimeEventAsync(new RealtimeClosedEvent("s2", "hang_up"),
            CancellationToken.None).WaitAsync(Guard);
        Assert.AreEqual(AssistantCallState.Idle, o.State);
        Assert.AreEqual(0, first.HangUpCount, "迟到的旧计时循环不得挂断已释放的会话");
        Assert.AreEqual(1, next.HangUpCount, "重试后新会话应仅自动挂断一次");
        Assert.AreEqual(1, next.DisposeCount);
    }

    // 在挂断审批前按 Debug 日志的结构化字段拦截，让旧代计时循环在新会话激活后才恢复。
    private sealed class IdleTimeoutGate(ManualResetEventSlim resume) : ILogger<AssistantSessionOrchestrator>
    {
        public TaskCompletionSource OldTimeout { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> OldResumed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> NewTimeout { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Debug;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel) || state is not IEnumerable<KeyValuePair<string, object?>> fields ||
                !fields.Any(field => field.Key == "Seconds"))
            {
                return;
            }

            switch (fields.FirstOrDefault(field => field.Key == "SessionId").Value)
            {
                case "s1":
                    OldTimeout.TrySetResult();
                    OldResumed.TrySetResult(resume.Wait(Guard));
                    break;
                case "s2":
                    // 即使测试线程暂时未获调度，也先让它断言新会话已激活。
                    NewTimeout.TrySetResult(resume.Wait(Guard));
                    break;
            }
        }
    }

    private static async Task StopAndRestartAsync(
        AssistantSessionOrchestrator o, FakeRealtimeSession first, FakeRealtimeSession next)
    {
        await o.StopAsync().WaitAsync(Guard);
        Assert.AreEqual(AssistantCallState.Idle, o.State, "强停无需等待对端收尾");
        Assert.AreEqual(1, first.DisposeCount);
        Assert.IsTrue(await StartAsync(o, "s2", next).WaitAsync(Guard));
        Assert.AreEqual(AssistantCallState.Active, o.State);
    }

    private static void AssertOnlyNewSessionActive(
        AssistantSessionOrchestrator o, FakeRealtimeSession first, FakeRealtimeSession next)
    {
        Assert.AreEqual(AssistantCallState.Active, o.State);
        Assert.AreEqual(1, first.DisposeCount);
        Assert.AreEqual(1, next.StartCount);
        Assert.AreEqual(0, next.DisposeCount);
        Assert.AreEqual(0, next.HangUpCount);
        o.AcceptInput([0.25f], 16000);
        Assert.AreEqual(0, first.PushCount);
        Assert.AreEqual(1, next.PushCount, "重启后输入应只送往新会话");
    }

    private static Task<bool> StartAsync(AssistantSessionOrchestrator o, string id, FakeRealtimeSession session)
    {
        var options = new RealtimeSessionOptions("fake", "fake-model", "fake-voice", [], TimeSpan.FromSeconds(6));
        return o.StartAssistantAsync(id, options, session, CancellationToken.None);
    }

    private static AssistantSessionOrchestrator Create(ILogger<AssistantSessionOrchestrator>? logger = null)
    {
        AssistantSessionOrchestrator? o = null;
        var tool = new HangUpTool(signal => o!.HandleHangUpRequested(signal));
        var dispatcher = new AiToolDispatcher(new AiToolRegistry(Array.Empty<IAiToolProvider>()));
        o = new AssistantSessionOrchestrator(new AssistantCallStateMachine(), dispatcher, tool, logger: logger);
        return o;
    }
}
