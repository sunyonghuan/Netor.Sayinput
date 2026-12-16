// AiToolDispatcher 单元测试：会话门控、按 CallId 去重、会话切换清缓存、超时与取消、构造校验。
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.Tools;

/// <summary>
/// <see cref="AiToolDispatcher"/> 的调度行为测试。
/// 使用本文件内的 <see cref="DelayToolHandler"/> 假工具控制执行时机，
/// 超时与取消用例的等待均留足余量，避免时序抖动。
/// </summary>
[TestClass]
public sealed class AiToolDispatcherTests
{
    /// <summary>等待假工具进入执行的兜底上限：远大于正常调度耗时，仅防挂死。</summary>
    private static readonly TimeSpan StartedWaitLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 用例 1：激活会话后正常执行，返回 Success 且处理器恰好执行一次。
    /// </summary>
    [TestMethod]
    public async Task Dispatch_ActiveSession_ExecutesOnceAndSucceeds()
    {
        var handler = new DelayToolHandler();
        var dispatcher = CreateDispatcher(handler);
        dispatcher.ActivateSession("s1");

        var result = await dispatcher.DispatchAsync(CreateCall(), CancellationToken.None);

        Assert.IsTrue(result.Success);
        Assert.IsNull(result.ErrorKind);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 2：同活动会话内同 CallId 重复调用幂等：回送首次结果，处理器只执行一次。
    /// </summary>
    [TestMethod]
    public async Task Dispatch_SameCallIdSequential_ReturnsCachedResult()
    {
        var handler = new DelayToolHandler();
        var dispatcher = CreateDispatcher(handler);
        dispatcher.ActivateSession("s1");
        var call = CreateCall();

        var first = await dispatcher.DispatchAsync(call, CancellationToken.None);
        var second = await dispatcher.DispatchAsync(call, CancellationToken.None);

        Assert.IsTrue(first.Success);
        Assert.IsTrue(second.Success);
        // AiToolResult 为 record，值相等即回送了同一份首次结果。
        Assert.AreEqual(first, second);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 3：并发同 CallId 只执行一次：门闩挂起首次执行，两个并发 Dispatch
    /// 等待同一任务，放行后计数仍为 1 且结果等值。
    /// </summary>
    [TestMethod]
    public async Task Dispatch_SameCallIdConcurrent_ExecutesOnlyOnce()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new DelayToolHandler
        {
            Behavior = async _ =>
            {
                await gate.Task.ConfigureAwait(false);
                return AiToolResult.Ok("{\"ok\":true}");
            },
        };
        var dispatcher = CreateDispatcher(handler);
        dispatcher.ActivateSession("s1");
        var call = CreateCall();

        var first = dispatcher.DispatchAsync(call, CancellationToken.None).AsTask();
        var second = dispatcher.DispatchAsync(call, CancellationToken.None).AsTask();

        // 确认首次执行已进入处理器并被门闩挂起，再放行，保证并发窗口真实存在。
        await handler.Started.Task.WaitAsync(StartedWaitLimit);
        gate.SetResult();
        var results = await Task.WhenAll(first, second);

        Assert.IsTrue(results[0].Success);
        Assert.IsTrue(results[1].Success);
        Assert.AreEqual(results[0], results[1]);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 4：无活动会话时拒绝执行：Fail StaleSession，处理器零调用。
    /// </summary>
    [TestMethod]
    public async Task Dispatch_NoActiveSession_FailsStaleSession()
    {
        var handler = new DelayToolHandler();
        var dispatcher = CreateDispatcher(handler);

        var result = await dispatcher.DispatchAsync(CreateCall(), CancellationToken.None);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AiToolErrorKind.StaleSession, result.ErrorKind);
        var expectedZero = 0;
        Assert.AreEqual(expectedZero, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 5：会话已切换后旧凭据调用被拒绝：Fail StaleSession，处理器零调用。
    /// </summary>
    [TestMethod]
    public async Task Dispatch_StaleSessionAfterSwitch_FailsStaleSession()
    {
        var handler = new DelayToolHandler();
        var dispatcher = CreateDispatcher(handler);
        dispatcher.ActivateSession("s1");
        dispatcher.ActivateSession("s2");

        var result = await dispatcher.DispatchAsync(CreateCall(sessionId: "s1"), CancellationToken.None);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AiToolErrorKind.StaleSession, result.ErrorKind);
        var expectedZero = 0;
        Assert.AreEqual(expectedZero, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 6：停用当前会话后调用被拒绝：Fail StaleSession，处理器零调用。
    /// </summary>
    [TestMethod]
    public async Task Dispatch_AfterDeactivate_FailsStaleSession()
    {
        var handler = new DelayToolHandler();
        var dispatcher = CreateDispatcher(handler);
        dispatcher.ActivateSession("s1");
        dispatcher.DeactivateSession("s1");

        var result = await dispatcher.DispatchAsync(CreateCall(), CancellationToken.None);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AiToolErrorKind.StaleSession, result.ErrorKind);
        var expectedZero = 0;
        Assert.AreEqual(expectedZero, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 7：停用非活动凭据为无操作：原会话调用仍成功执行。
    /// </summary>
    [TestMethod]
    public async Task Deactivate_DifferentSession_IsNoOp()
    {
        var handler = new DelayToolHandler();
        var dispatcher = CreateDispatcher(handler);
        dispatcher.ActivateSession("s1");
        dispatcher.DeactivateSession("s2");

        var result = await dispatcher.DispatchAsync(CreateCall(), CancellationToken.None);

        Assert.IsTrue(result.Success);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 8：会话切换清空去重缓存：新会话同 CallId 重新执行，计数累加到 2。
    /// </summary>
    [TestMethod]
    public async Task ActivateSession_NewSession_ClearsDedupCache()
    {
        var handler = new DelayToolHandler();
        var dispatcher = CreateDispatcher(handler);
        dispatcher.ActivateSession("s1");

        var first = await dispatcher.DispatchAsync(CreateCall(), CancellationToken.None);
        Assert.IsTrue(first.Success);

        dispatcher.ActivateSession("s2");
        var second = await dispatcher.DispatchAsync(CreateCall(sessionId: "s2"), CancellationToken.None);

        Assert.IsTrue(second.Success);
        var expectedCount = 2;
        Assert.AreEqual(expectedCount, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 9：执行超过 200ms 超时上限：Fail TimedOut，处理器只执行一次；
    /// 重复 Dispatch 回送缓存的超时结果，不自动重试。
    /// </summary>
    [TestMethod]
    public async Task Dispatch_ExceedsTimeout_FailsTimedOutWithoutRetry()
    {
        var handler = new DelayToolHandler
        {
            // 长时间延迟且响应链接令牌：超时触发后延迟立即取消，用例不真等 5 秒。
            Behavior = async ct =>
            {
                await Task.Delay(5000, ct).ConfigureAwait(false);
                return AiToolResult.Ok("{\"ok\":true}");
            },
        };
        var dispatcher = CreateDispatcher(handler, TimeSpan.FromMilliseconds(200));
        dispatcher.ActivateSession("s1");
        var call = CreateCall();

        var first = await dispatcher.DispatchAsync(call, CancellationToken.None);

        Assert.IsFalse(first.Success);
        Assert.AreEqual(AiToolErrorKind.TimedOut, first.ErrorKind);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, handler.InvocationCount);

        // 同 CallId 再来一次：命中缓存的失败结果，不重试、计数不变。
        var second = await dispatcher.DispatchAsync(call, CancellationToken.None);
        Assert.AreEqual(first, second);
        Assert.AreEqual(expectedCount, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 10：执行挂起时外部取消：Fail Cancelled（区别于超时类别）。
    /// </summary>
    [TestMethod]
    public async Task Dispatch_ExternalCancellation_FailsCancelled()
    {
        var handler = new DelayToolHandler
        {
            // 无限等待且响应令牌：只有外部取消能结束执行。
            Behavior = async ct =>
            {
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                return AiToolResult.Ok("{\"ok\":true}");
            },
        };
        var dispatcher = CreateDispatcher(handler);
        dispatcher.ActivateSession("s1");
        using var cts = new CancellationTokenSource();

        var pending = dispatcher.DispatchAsync(CreateCall(), cts.Token).AsTask();

        // 确认处理器已挂起再取消，保证走的是执行中取消路径。
        await handler.Started.Task.WaitAsync(StartedWaitLimit);
        cts.Cancel();
        var result = await pending;

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AiToolErrorKind.Cancelled, result.ErrorKind);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 11：未知工具名：Fail UnknownTool；同 CallId 二次 Dispatch 回送缓存失败结果。
    /// </summary>
    [TestMethod]
    public async Task Dispatch_UnknownTool_FailsAndCachesFailure()
    {
        var handler = new DelayToolHandler();
        var dispatcher = CreateDispatcher(handler);
        dispatcher.ActivateSession("s1");
        var call = CreateCall(name: "nope");

        var first = await dispatcher.DispatchAsync(call, CancellationToken.None);
        var second = await dispatcher.DispatchAsync(call, CancellationToken.None);

        Assert.IsFalse(first.Success);
        Assert.AreEqual(AiToolErrorKind.UnknownTool, first.ErrorKind);
        Assert.IsFalse(second.Success);
        Assert.AreEqual(AiToolErrorKind.UnknownTool, second.ErrorKind);
        Assert.AreEqual(first, second);
        var expectedZero = 0;
        Assert.AreEqual(expectedZero, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 12：参数缺必填字段（{}）：适配器判 InvalidArguments，处理器零调用。
    /// </summary>
    [TestMethod]
    public async Task Dispatch_InvalidArguments_FailsBeforeHandler()
    {
        var handler = new DelayToolHandler();
        var dispatcher = CreateDispatcher(handler);
        dispatcher.ActivateSession("s1");

        var result = await dispatcher.DispatchAsync(CreateCall(argumentsJson: "{}"), CancellationToken.None);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AiToolErrorKind.InvalidArguments, result.ErrorKind);
        var expectedZero = 0;
        Assert.AreEqual(expectedZero, handler.InvocationCount);
    }

    /// <summary>
    /// 用例 13：构造校验：超时上限为零时抛 ArgumentOutOfRangeException。
    /// </summary>
    [TestMethod]
    public void Constructor_ZeroTimeout_ThrowsArgumentOutOfRange()
    {
        var registry = new AiToolRegistry(Array.Empty<IAiToolProvider>());

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new AiToolDispatcher(registry, TimeSpan.Zero));
    }

    /// <summary>用假工具处理器搭建「适配器 → 注册表 → 调度器」最小链路。</summary>
    private static AiToolDispatcher CreateDispatcher(DelayToolHandler handler, TimeSpan? timeout = null)
    {
        var adapter = new AiToolAdapter<SampleToolArguments>(
            "sample_tool",
            "测试",
            SampleToolServiceCollectionExtensions.SampleParameters,
            SampleToolJsonContext.Default.SampleToolArguments,
            handler);
        var registry = new AiToolRegistry(new IAiToolProvider[] { new StaticToolProvider(adapter) });
        return new AiToolDispatcher(registry, timeout);
    }

    /// <summary>构造标准工具调用请求；默认 s1/r1/c1/sample_tool 与合法参数。</summary>
    private static AssistantToolCall CreateCall(
        string sessionId = "s1",
        string callId = "c1",
        string name = "sample_tool",
        string argumentsJson = "{\"title\":\"x\"}")
        => new(sessionId, "r1", callId, name, argumentsJson);

    /// <summary>
    /// 假工具处理器：Interlocked 计数、进入执行即置位 <see cref="Started"/> 信号，
    /// 可通过 <see cref="Behavior"/> 配置挂起、延迟或取消行为；缺省立即返回成功。
    /// </summary>
    private sealed class DelayToolHandler : IAiTool<SampleToolArguments>
    {
        private int _invocationCount;

        /// <summary>累计进入处理器的次数（并发安全读取）。</summary>
        public int InvocationCount => Volatile.Read(ref _invocationCount);

        /// <summary>首次进入处理器时置位，供测试确认执行已挂起。</summary>
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>自定义执行行为；为 null 时立即返回固定成功 JSON。</summary>
        public Func<CancellationToken, ValueTask<AiToolResult>>? Behavior { get; init; }

        /// <inheritdoc />
        public ValueTask<AiToolResult> ExecuteAsync(
            AiToolCallContext context, SampleToolArguments arguments, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _invocationCount);
            Started.TrySetResult();
            return Behavior is not null
                ? Behavior(cancellationToken)
                : ValueTask.FromResult(AiToolResult.Ok("{\"ok\":true}"));
        }
    }
}