using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.Services;

public sealed partial class AssistantSessionOrchestratorTests
{
    /// <summary>
    /// 用例 11（5c-T1a）：Active 期间收到匹配凭据的 OutputInterrupted（0x94）→ Interrupting，
    /// Provider 已完成本地停播，主程序不关闭会话（DisposeCount 保持 0）。
    /// </summary>
    [TestMethod]
    public async Task OutputInterrupted_MovesToInterrupting()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(new RealtimeOutputInterruptedEvent("s1", "r1", "t1", "user_speech"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Interrupting);

            Assert.AreEqual(0, session.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 12（5c-T1a）：Interrupting 态收到 ResponseDone（0x95）→ InterruptCompleted 回 Active。
    /// </summary>
    [TestMethod]
    public async Task Interrupting_ResponseDone_ReturnsActive()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(new RealtimeOutputInterruptedEvent("s1", "r1", "t1", "user_speech"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Interrupting);

            session.Inject(new RealtimeResponseDoneEvent("s1", "r1", "completed"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Active);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 13（5c-T1a）：Active 态收到 ResponseDone 不产生状态转移，观察窗后仍 Active。
    /// </summary>
    [TestMethod]
    public async Task Active_ResponseDone_StaysActive()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(new RealtimeResponseDoneEvent("s1", "r1", "completed"));
            await Task.Delay(150);

            Assert.AreEqual(AssistantCallState.Active, o.State);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 14（5c-T1a）：迟到凭据 "old" 的 OutputInterrupted 被状态机 Ignored：
    /// 状态保持 Active，且不计入迟到字幕丢弃计数（DroppedCaptionCount 保持 0）。
    /// </summary>
    [TestMethod]
    public async Task StaleSessionOutputInterrupted_Ignored()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            // 凭据 "old" 与当前活动会话 "s1" 不匹配，读取循环消费后应被丢弃。
            session.Inject(new RealtimeOutputInterruptedEvent("old", "r9", "t9", "user_speech"));
            await Task.Delay(150);

            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(0L, o.DroppedCaptionCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 15（5c-T1a）：打断作废 r1 后，r1 的迟到字幕被丢弃计数（DroppedCaptionCount==1）；
    /// 未作废 r2 的字幕正常走媒体计数路径不增丢弃数；旧凭据 "old" 的字幕直接丢弃也不增丢弃数。
    /// </summary>
    [TestMethod]
    public async Task LateCaption_OfInvalidatedResponse_Dropped()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            // 打断作废 r1：InvalidateResponseEffect 把 r1 加入作废集合。
            session.Inject(new RealtimeOutputInterruptedEvent("s1", "r1", "t1", "user_speech"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Interrupting);

            // r1 的迟到字幕：已作废 → 丢弃计数 +1。
            session.Inject(new RealtimeCaptionEvent("s1",
                new AssistantCaption("s1", "r1", "t1", "被打断的旧回复", IsFinal: true, DateTimeOffset.UtcNow)));
            await WaitUntilAsync(() => o.DroppedCaptionCount == 1);

            // 未作废的 r2 字幕：正常走媒体计数路径，不增丢弃数。
            session.Inject(new RealtimeCaptionEvent("s1",
                new AssistantCaption("s1", "r2", "t2", "新回复", IsFinal: true, DateTimeOffset.UtcNow)));
            await Task.Delay(150);
            Assert.AreEqual(1L, o.DroppedCaptionCount);

            // 旧凭据 "old" 的字幕：SessionId 不匹配直接丢弃，不计入迟到字幕丢弃数。
            session.Inject(new RealtimeCaptionEvent("old",
                new AssistantCaption("old", "r1", "t1", "跨会话迟到字幕", IsFinal: true, DateTimeOffset.UtcNow)));
            await Task.Delay(150);
            Assert.AreEqual(1L, o.DroppedCaptionCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 19（5c-T1b B组）：打断收尾后上行恢复：Interrupting 期间推一段（转发），
    /// 注入 ResponseDone 回 Active 后再推一段（仍转发），PushCount 累计恰 2。
    /// </summary>
    [TestMethod]
    public async Task InterruptCompleted_ThenAcceptInput_Continues()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(new RealtimeOutputInterruptedEvent("s1", "r1", "t1", "user_speech"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Interrupting);

            // Interrupting 期间第一段：门控允许转发。
            o.AcceptInput(stackalloc float[16], 16000);
            Assert.AreEqual(1, session.PushCount);

            // 打断收尾完成回 Active。
            session.Inject(new RealtimeResponseDoneEvent("s1", "r1", "completed"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Active);

            // Active 第二段：继续转发，累计恰 2。
            o.AcceptInput(stackalloc float[16], 16000);
            Assert.AreEqual(2, session.PushCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }
}