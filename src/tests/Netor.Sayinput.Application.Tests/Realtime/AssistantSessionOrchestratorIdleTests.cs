using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tests.Services;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.Realtime;

/// <summary>
/// 闭环修正 B：助理会话空闲自动挂断——会话建立后 N 秒无活动触发与 hang_up 相同的路径；
/// 用户语音活动与模型回复事件（字幕 / ResponseDone）均重置计时。
/// </summary>
[TestClass]
public sealed class AssistantSessionOrchestratorIdleTests
{
    private static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(600);

    private sealed class FakeSpeechActivity : IUserSpeechActivity
    {
        public event Action? SpeechDetected;

        public void Raise() => SpeechDetected?.Invoke();
    }

    private static (AssistantSessionOrchestrator O, FakeRealtimeSession S) Create(TimeSpan? idle = null, FakeSpeechActivity? activity = null)
    {
        var machine = new AssistantCallStateMachine();
        var dispatcher = new AiToolDispatcher(new AiToolRegistry(Array.Empty<IAiToolProvider>()));
        AssistantSessionOrchestrator? o = null;
        var tool = new HangUpTool(s => o!.HandleHangUpRequested(s));
        var session = new FakeRealtimeSession();
        o = new AssistantSessionOrchestrator(machine, dispatcher, tool, logger: NullLogger<AssistantSessionOrchestrator>.Instance);
        o.ConfigureIdleHangUp(idle ?? Idle, activity);
        return (o, session);
    }

    private static RealtimeSessionOptions Options() => new(
        ProviderId: "fake", Model: "m", VoiceId: "v", Tools: [], HangUpTimeout: TimeSpan.FromSeconds(6));

    private static async Task StartAsync(AssistantSessionOrchestrator o, FakeRealtimeSession s)
        => Assert.IsTrue(await o.StartAssistantAsync("s1", Options(), s, CancellationToken.None));

    /// <summary>50ms 轮询等待条件成立；超过 timeoutMs 仍未成立则断言失败。</summary>
    private static async Task WaitUntilAsync(Func<bool> cond, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!cond())
        {
            if (Environment.TickCount64 >= deadline)
            {
                Assert.Fail("等待条件超时");
            }

            await Task.Delay(50);
        }
    }

    /// <summary>用例 1：会话建立后无任何活动，按时限触发与 hang_up 相同的路径（HangUpAsync 恰一次，HangingUp）。</summary>
    [TestMethod]
    public async Task Idle_NoActivity_HangsUpAfterTimeout()
    {
        var (o, session) = Create();
        try
        {
            await StartAsync(o, session);
            await WaitUntilAsync(() => session.HangUpCount == 1, 2000);
            Assert.AreEqual(AssistantCallState.HangingUp, o.State);

            // Provider 回 CallClosed 后回 Idle，与 hang_up 工具挂断的收尾一致。
            session.Inject(new RealtimeClosedEvent("s1", "hang_up"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Idle);
            Assert.AreEqual(1, session.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 2：时限内持续有用户语音活动则不挂断；活动停止后按原时限挂断。</summary>
    [TestMethod]
    public async Task Idle_UserSpeech_ResetsTimer()
    {
        var activity = new FakeSpeechActivity();
        var (o, session) = Create(activity: activity);
        try
        {
            await StartAsync(o, session);
            for (var i = 0; i < 6; i++)
            {
                await Task.Delay(200);
                activity.Raise();
            }

            // 已持续 1.2s（两倍时限）仍在通话中。
            Assert.AreEqual(0, session.HangUpCount);
            Assert.AreEqual(AssistantCallState.Active, o.State);

            await WaitUntilAsync(() => session.HangUpCount == 1, 2000);
            Assert.AreEqual(1, session.HangUpCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 3：模型回复中（字幕事件）重置计时，字幕停止后按原时限挂断。</summary>
    [TestMethod]
    public async Task Idle_ModelCaption_ResetsTimer()
    {
        var (o, session) = Create();
        try
        {
            await StartAsync(o, session);
            for (var i = 0; i < 6; i++)
            {
                await Task.Delay(200);
                session.Inject(new RealtimeCaptionEvent("s1", new AssistantCaption("s1", "r1", "t1", "片段", false, DateTimeOffset.UtcNow)));
            }

            Assert.AreEqual(0, session.HangUpCount);
            Assert.AreEqual(AssistantCallState.Active, o.State);

            await WaitUntilAsync(() => session.HangUpCount == 1, 2000);
            Assert.AreEqual(1, session.HangUpCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 4：模型回复完成（ResponseDone）重置计时。</summary>
    [TestMethod]
    public async Task Idle_ResponseDone_ResetsTimer()
    {
        var (o, session) = Create();
        try
        {
            await StartAsync(o, session);
            for (var i = 0; i < 6; i++)
            {
                await Task.Delay(200);
                session.Inject(new RealtimeResponseDoneEvent("s1", "r" + i, "completed"));
            }

            Assert.AreEqual(0, session.HangUpCount);
            Assert.AreEqual(AssistantCallState.Active, o.State);

            await WaitUntilAsync(() => session.HangUpCount == 1, 2000);
            Assert.AreEqual(1, session.HangUpCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 5：<c>assistant.idleHangUpSeconds</c> 缺省为 30；旧键 hangUpTimeoutMs 语义不变。</summary>
    [TestMethod]
    public void IdleHangUpSeconds_DefaultsTo30()
    {
        var options = new AssistantOptions();

        Assert.AreEqual(30, options.IdleHangUpSeconds);
        Assert.AreEqual(6000, options.HangUpTimeoutMs);
    }
}
