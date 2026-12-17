using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.Services;

/// <summary>
/// 字幕出口（<see cref="AssistantSessionOrchestrator.OnCaption"/>）单元测试
/// （「助手对话时玻璃面板不显示 AI 回复文字」缺陷）。
/// <para>
/// 根因：读取循环收到 <see cref="RealtimeCaptionEvent"/> 后只计数不转发，文字从未到达 UI 层。
/// 这里锁住：通过校验的字幕恰调用一次且参数原样透传；SessionId 不匹配、回复已作废时不调用；
/// 回调抛异常只记日志，会话不失败、读取循环不中断。
/// </para>
/// </summary>
public sealed partial class AssistantSessionOrchestratorTests
{
    private const string CaptionResponseId = "r00000001";

    private const string CaptionTurnId = "t00000001";

    /// <summary>构造一条字幕事件（默认凭据 s1、固定 Response/Turn）。</summary>
    private static RealtimeCaptionEvent Caption(string text, bool isFinal, string sessionId = "s1") => new(
        sessionId,
        new AssistantCaption(sessionId, CaptionResponseId, CaptionTurnId, text, isFinal, DateTimeOffset.Now));

    /// <summary>
    /// 用例 C1：Active 期间收到匹配凭据的 Caption → OnCaption 恰调用一次，参数为事件内的 AssistantCaption 原样透传。
    /// </summary>
    [TestMethod]
    public async Task Caption_ForwardsToOnCaption_WithOriginalPayload()
    {
        var received = new System.Collections.Generic.List<AssistantCaption>();
        var (o, _, session) = Create();
        o.OnCaption = c =>
        {
            lock (received)
            {
                received.Add(c);
            }

            return Task.CompletedTask;
        };
        try
        {
            await StartAsync(o, session);

            var expected = Caption("你好，今天", isFinal: false);
            session.Inject(expected);
            await WaitUntilAsync(() => { lock (received) { return received.Count == 1; } });
            // 再给一小段观察窗：确认不会因 goto default 之外的路径重复转发。
            await Task.Delay(150);

            AssistantCaption actual;
            lock (received)
            {
                Assert.AreEqual(1, received.Count, "一条字幕事件应恰好转发一次");
                actual = received[0];
            }

            Assert.AreEqual(expected.Caption, actual, "应原样透传事件内的 AssistantCaption");
            Assert.AreEqual("你好，今天", actual.Text);
            Assert.AreEqual(CaptionResponseId, actual.ResponseId);
            Assert.AreEqual(CaptionTurnId, actual.TurnId);
            Assert.IsFalse(actual.IsFinal);
            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(0, o.DroppedCaptionCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 C2：非终稿后跟终稿 → 按到达顺序各转发一次，终稿标记原样透传。</summary>
    [TestMethod]
    public async Task Caption_PartialThenFinal_ForwardsInOrder()
    {
        var received = new System.Collections.Generic.List<AssistantCaption>();
        var (o, _, session) = Create();
        o.OnCaption = c =>
        {
            lock (received)
            {
                received.Add(c);
            }

            return Task.CompletedTask;
        };
        try
        {
            await StartAsync(o, session);

            session.Inject(Caption("你好，今天", isFinal: false));
            session.Inject(Caption("你好，今天天气不错。", isFinal: true));
            await WaitUntilAsync(() => { lock (received) { return received.Count == 2; } });

            AssistantCaption[] all;
            lock (received)
            {
                all = received.ToArray();
            }

            Assert.IsFalse(all[0].IsFinal);
            Assert.AreEqual("你好，今天", all[0].Text);
            Assert.IsTrue(all[1].IsFinal, "终稿应带 IsFinal=true，供面板替换草稿");
            Assert.AreEqual("你好，今天天气不错。", all[1].Text);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 C3：SessionId 不匹配当前凭据的字幕被丢弃：OnCaption 不调用，不计入作废丢弃计数。</summary>
    [TestMethod]
    public async Task Caption_StaleSession_NotForwarded()
    {
        var calls = 0;
        var (o, _, session) = Create();
        o.OnCaption = _ =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        };
        try
        {
            await StartAsync(o, session);

            session.Inject(Caption("过期会话的字幕", isFinal: true, sessionId: "old"));
            await Task.Delay(200);

            Assert.AreEqual(0, Volatile.Read(ref calls), "迟到凭据的字幕不得到达 UI");
            Assert.AreEqual(0, o.DroppedCaptionCount, "SessionId 不匹配走 Ignored 口径，不计入作废丢弃");
            Assert.AreEqual(AssistantCallState.Active, o.State);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 C4：回复被作废后（OutputInterrupted → Interrupting → ResponseDone 回 Active），
    /// 该 ResponseId 的迟到字幕不再转发，并计入 DroppedCaptionCount。
    /// </summary>
    [TestMethod]
    public async Task Caption_InvalidatedResponse_NotForwarded()
    {
        var calls = 0;
        var (o, _, session) = Create();
        o.OnCaption = _ =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        };
        try
        {
            await StartAsync(o, session);

            // 作废 r00000001：打断该回复并完成收尾，回到 Active。
            session.Inject(new RealtimeOutputInterruptedEvent("s1", CaptionResponseId, CaptionTurnId, "user_speech"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Interrupting);
            session.Inject(new RealtimeResponseDoneEvent("s1", CaptionResponseId, "completed"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Active);

            // 已作废回复的迟到字幕。
            session.Inject(Caption("被打断的旧回复", isFinal: true));
            await WaitUntilAsync(() => o.DroppedCaptionCount == 1);
            await Task.Delay(150);

            Assert.AreEqual(0, Volatile.Read(ref calls), "作废回复的迟到字幕不得到达 UI");
            Assert.AreEqual(1, o.DroppedCaptionCount);
            Assert.AreEqual(AssistantCallState.Active, o.State);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 C5：OnCaption 抛异常只记日志：会话保持 Active，后续字幕仍能转发。</summary>
    [TestMethod]
    public async Task Caption_CallbackThrows_SessionSurvives()
    {
        var okCalls = 0;
        var (o, _, session) = Create();
        o.OnCaption = _ => throw new InvalidOperationException("面板挂了");
        try
        {
            await StartAsync(o, session);

            session.Inject(Caption("第一条", isFinal: false));
            // 第一条被消费（回调抛异常被编排器吞掉）：观察窗内状态必须仍是 Active。
            await Task.Delay(200);
            Assert.AreEqual(AssistantCallState.Active, o.State, "字幕回调异常不得使会话失败");

            // 换成正常回调，第二条应照常转发，读取循环没有因异常中断。

            // 第二条应照常转发（回调不再抛），会话没有因此失败。
            o.OnCaption = _ =>
            {
                Interlocked.Increment(ref okCalls);
                return Task.CompletedTask;
            };
            session.Inject(Caption("第二条", isFinal: true));
            await WaitUntilAsync(() => Volatile.Read(ref okCalls) == 1);

            Assert.AreEqual(AssistantCallState.Active, o.State, "字幕回调异常不得使会话失败");
            Assert.AreEqual(0, session.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 C6：未挂 OnCaption 时字幕照常被消费（不抛异常），状态保持 Active。</summary>
    [TestMethod]
    public async Task Caption_NoCallback_StillConsumed()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(Caption("无人接收的字幕", isFinal: true));
            await Task.Delay(200);

            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(0, session.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }
}
