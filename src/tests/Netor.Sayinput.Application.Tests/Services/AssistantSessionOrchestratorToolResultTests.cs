using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.Services;

/// <summary>
/// <see cref="AssistantSessionOrchestrator"/> 工具结果回送接缝单元测试（9c 批次 B2）：
/// 用 <see cref="FakeRealtimeSession"/> 注入 <see cref="RealtimeToolCallEvent"/>，
/// 验证结果绑定原 ResponseId/CallId、无回调时丢弃、旧会话结果不回送。
/// </summary>
[TestClass]
public sealed class AssistantSessionOrchestratorToolResultTests
{
    private const string ResponseId = "r00000001";
    private const string CallId = "c1";

    /// <summary>测试用假工具：固定返回成功，不产生任何副作用（避免 hang_up 收尾干扰断言）。</summary>
    private sealed class FakeEchoTool : IAiTool
    {
        public const string ToolName = "fake_echo";

        public AiToolDescriptor Descriptor { get; } = new(ToolName, "测试用假工具", "{\"type\":\"object\"}");

        public ValueTask<AiToolResult> InvokeAsync(
            AiToolCallContext context, ReadOnlyMemory<byte> argumentsUtf8, CancellationToken cancellationToken)
            => ValueTask.FromResult(AiToolResult.Ok("{}"));
    }

    /// <summary>组装被测编排器：状态机 + 注册假工具的调度器 + 假会话，并绑定回送回调。</summary>
    private static (AssistantSessionOrchestrator O, FakeRealtimeSession Session) Create(
        Func<AssistantToolResult, Task>? onToolResult)
    {
        var machine = new AssistantCallStateMachine();
        var registry = new AiToolRegistry(new IAiToolProvider[] { new Netor.Sayinput.Application.Tests.Tools.StaticToolProvider(new FakeEchoTool()) });
        var dispatcher = new AiToolDispatcher(registry);
        AssistantSessionOrchestrator? o = null;
        var hangUpTool = new HangUpTool(s => o!.HandleHangUpRequested(s));
        var session = new FakeRealtimeSession();
        o = new AssistantSessionOrchestrator(machine, dispatcher, hangUpTool, onToolResult);
        return (o, session);
    }

    /// <summary>构造最小合法的会话打开参数（Provider 由假会话承载）。</summary>
    private static RealtimeSessionOptions Options() => new(
        ProviderId: "fake",
        Model: "fake-model",
        VoiceId: "fake-voice",
        Tools: Array.Empty<RealtimeToolDescriptor>(),
        HangUpTimeout: TimeSpan.FromSeconds(6));

    /// <summary>构造一条假工具调用事件（SessionId 指定，ResponseId/CallId 固定）。</summary>
    private static RealtimeToolCallEvent ToolCall(string sessionId) => new(
        sessionId,
        new AssistantToolCall(sessionId, ResponseId, CallId, FakeEchoTool.ToolName, "{}"));

    /// <summary>50ms 轮询等待条件成立；超过 timeoutMs 仍未成立则断言失败。</summary>
    private static async Task WaitUntilAsync(Func<bool> cond, int timeoutMs = 2000)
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

    /// <summary>用例 1：回送结果绑定原 ResponseId 与 CallId。</summary>
    [TestMethod]
    public async Task ToolResult_CarriesOriginalResponseId()
    {
        AssistantToolResult? received = null;
        var (o, session) = Create(r => { received = r; return Task.CompletedTask; });
        try
        {
            Assert.IsTrue(await o.StartAssistantAsync("s1", Options(), session, CancellationToken.None));
            Assert.AreEqual(AssistantCallState.Active, o.State);

            session.Inject(ToolCall("s1"));
            await WaitUntilAsync(() => received is not null);

            Assert.IsNotNull(received);
            Assert.AreEqual(ResponseId, received.ResponseId);
            Assert.AreEqual(CallId, received.CallId);
            Assert.AreEqual("s1", received.SessionId);
            Assert.IsTrue(received.Success);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 2：无回送回调时工具结果被丢弃，不抛异常且会话保持 Active。</summary>
    [TestMethod]
    public async Task ToolResult_WithoutCallback_Dropped()
    {
        var (o, session) = Create(onToolResult: null);
        try
        {
            Assert.IsTrue(await o.StartAssistantAsync("s1", Options(), session, CancellationToken.None));

            session.Inject(ToolCall("s1"));
            await Task.Delay(300);

            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(0, session.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 3：会话 A 停止并启动会话 B 后，SessionId=A 的工具调用结果不得回送。</summary>
    [TestMethod]
    public async Task ToolResult_FromOldSession_NotDelivered()
    {
        var count = 0;
        var (o, sessionA) = Create(_ => { Interlocked.Increment(ref count); return Task.CompletedTask; });
        var sessionB = new FakeRealtimeSession();
        try
        {
            const string sessionIdA = "s1";
            Assert.IsTrue(await o.StartAssistantAsync(sessionIdA, Options(), sessionA, CancellationToken.None));
            await o.StopAsync();
            Assert.AreEqual(AssistantCallState.Idle, o.State);

            Assert.IsTrue(await o.StartAssistantAsync("s2", Options(), sessionB, CancellationToken.None));
            Assert.AreEqual(AssistantCallState.Active, o.State);

            // 迟到的旧会话工具调用经会话 B 的事件流到达（会话 A 已释放）。
            sessionB.Inject(ToolCall(sessionIdA));
            await Task.Delay(300);

            Assert.AreEqual(0, Volatile.Read(ref count));
            Assert.AreEqual(AssistantCallState.Active, o.State);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }
}
