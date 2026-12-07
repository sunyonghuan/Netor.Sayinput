// HangUpTool 单元测试：描述与空参数 Schema、空参数触发信号、门闩去重与回滚、参数拒绝、DI 注册与重名拒绝。
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Application.Tools;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Application.Tests.Tools;

/// <summary>
/// <see cref="HangUpTool"/> 的行为测试（3c 裁定 1/2/4）：
/// 无参数校验、Interlocked 门闩只触发一次信号、回调异常回滚允许重试、
/// Reset 归零、DI 单例共享与注册表重名拒绝。
/// </summary>
[TestClass]
public sealed class HangUpToolTests
{
    /// <summary>构造一个典型的调用上下文（三标识与模型无关，由主程序调度时给定）。</summary>
    private static AiToolCallContext CreateContext() => new("s1", "r1", "c1");

    /// <summary>
    /// 描述正确：Name=hang_up、Description 非空，参数 Schema 根 type=object、
    /// properties 为空对象且无 required 键。
    /// </summary>
    [TestMethod]
    public void Descriptor_NameAndEmptySchema_AreCorrect()
    {
        var tool = new HangUpTool(_ => { });

        var expectedName = "hang_up";
        Assert.AreEqual(expectedName, tool.Descriptor.Name);
        Assert.IsFalse(string.IsNullOrWhiteSpace(tool.Descriptor.Description));

        using var document = JsonDocument.Parse(tool.Descriptor.ParametersJson);
        var root = document.RootElement;

        var expectedType = "object";
        Assert.AreEqual(expectedType, root.GetProperty("type").GetString());

        // properties 必须是空对象：无任何参数字段。
        var properties = root.GetProperty("properties");
        var expectedObjectKind = JsonValueKind.Object;
        Assert.AreEqual(expectedObjectKind, properties.ValueKind);
        Assert.IsFalse(properties.EnumerateObject().MoveNext());

        // 空参数工具不应出现 required 键。
        Assert.IsFalse(root.TryGetProperty("required", out _));
    }

    /// <summary>
    /// 空参数（空字节视为 {}）执行成功，且结束信号恰好触发一次，三标识与上下文一致。
    /// </summary>
    [TestMethod]
    public async Task InvokeAsync_EmptyArguments_SucceedsAndSignalsOnce()
    {
        var signals = new List<AssistantHangUpRequested>();
        var tool = new HangUpTool(signals.Add);
        var context = CreateContext();

        var result = await tool.InvokeAsync(context, ReadOnlyMemory<byte>.Empty, CancellationToken.None);

        Assert.IsTrue(result.Success);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, signals.Count);

        // 信号三标识须原样透传调用上下文。
        var signal = signals[0];
        Assert.AreEqual(context.SessionId, signal.SessionId);
        Assert.AreEqual(context.ResponseId, signal.ResponseId);
        Assert.AreEqual(context.CallId, signal.CallId);
    }

    /// <summary>
    /// 显式 "{}" 字节与空字节等价：同样执行成功。
    /// </summary>
    [TestMethod]
    public async Task InvokeAsync_EmptyObjectJson_Succeeds()
    {
        var signals = new List<AssistantHangUpRequested>();
        var tool = new HangUpTool(signals.Add);

        var result = await tool.InvokeAsync(
            CreateContext(), Encoding.UTF8.GetBytes("{}"), CancellationToken.None);

        Assert.IsTrue(result.Success);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, signals.Count);
    }

    /// <summary>
    /// 同一实例重复调用：两次均返回成功，但门闩保证信号只触发一次。
    /// </summary>
    [TestMethod]
    public async Task InvokeAsync_RepeatedCalls_SignalOnlyOnce()
    {
        var signals = new List<AssistantHangUpRequested>();
        var tool = new HangUpTool(signals.Add);
        var context = CreateContext();

        var first = await tool.InvokeAsync(context, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        var second = await tool.InvokeAsync(
            context, Encoding.UTF8.GetBytes("{}"), CancellationToken.None);

        Assert.IsTrue(first.Success);
        Assert.IsTrue(second.Success);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, signals.Count);
    }

    /// <summary>
    /// 非空参数拒绝：携带任何字段均返回 InvalidArguments，且不触发信号。
    /// </summary>
    [TestMethod]
    public async Task InvokeAsync_NonEmptyArguments_FailsInvalidArguments()
    {
        var signals = new List<AssistantHangUpRequested>();
        var tool = new HangUpTool(signals.Add);

        var result = await tool.InvokeAsync(
            CreateContext(), Encoding.UTF8.GetBytes("{\"reason\":\"x\"}"), CancellationToken.None);

        Assert.IsFalse(result.Success);
        var expectedKind = AiToolErrorKind.InvalidArguments;
        Assert.AreEqual(expectedKind, result.ErrorKind);
        var expectedCount = 0;
        Assert.AreEqual(expectedCount, signals.Count);
    }

    /// <summary>
    /// 非法 JSON 与根数组均拒绝：各返回 InvalidArguments，信号保持为 0。
    /// </summary>
    [TestMethod]
    public async Task InvokeAsync_InvalidJsonOrRootArray_FailsInvalidArguments()
    {
        var signals = new List<AssistantHangUpRequested>();
        var tool = new HangUpTool(signals.Add);
        var context = CreateContext();
        var expectedKind = AiToolErrorKind.InvalidArguments;

        // 非法 JSON 文本。
        var notJson = await tool.InvokeAsync(
            context, Encoding.UTF8.GetBytes("not json"), CancellationToken.None);
        Assert.IsFalse(notJson.Success);
        Assert.AreEqual(expectedKind, notJson.ErrorKind);

        // 根为数组，不是对象。
        var rootArray = await tool.InvokeAsync(
            context, Encoding.UTF8.GetBytes("[1]"), CancellationToken.None);
        Assert.IsFalse(rootArray.Success);
        Assert.AreEqual(expectedKind, rootArray.ErrorKind);

        var expectedCount = 0;
        Assert.AreEqual(expectedCount, signals.Count);
    }

    /// <summary>
    /// Reset 归零门闩后可再次触发：成功 → Reset → 成功，信号累计 2 次。
    /// </summary>
    [TestMethod]
    public async Task Reset_AllowsSecondSignal()
    {
        var signals = new List<AssistantHangUpRequested>();
        var tool = new HangUpTool(signals.Add);
        var context = CreateContext();

        var first = await tool.InvokeAsync(context, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        Assert.IsTrue(first.Success);

        // 模拟新会话 Activate：主程序调用 Reset 归零门闩。
        tool.Reset();

        var second = await tool.InvokeAsync(context, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        Assert.IsTrue(second.Success);

        var expectedCount = 2;
        Assert.AreEqual(expectedCount, signals.Count);
    }

    /// <summary>
    /// 回调抛异常时门闩回滚：第一次返回 ExecutionFailed（含异常消息），
    /// 第二次重试成功且信号恰好触发一次。
    /// </summary>
    [TestMethod]
    public async Task InvokeAsync_CallbackThrows_RollsBackLatchAndRetries()
    {
        var signals = new List<AssistantHangUpRequested>();
        var callbackCount = 0;
        var tool = new HangUpTool(signal =>
        {
            callbackCount++;
            if (callbackCount == 1)
            {
                throw new InvalidOperationException("boom");
            }

            signals.Add(signal);
        });
        var context = CreateContext();

        // 第一次：回调抛异常 → ExecutionFailed，错误说明含原始异常消息。
        var first = await tool.InvokeAsync(context, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        Assert.IsFalse(first.Success);
        var expectedKind = AiToolErrorKind.ExecutionFailed;
        Assert.AreEqual(expectedKind, first.ErrorKind);
        Assert.IsNotNull(first.Error);
        StringAssert.Contains(first.Error, "boom");
        var expectedZero = 0;
        Assert.AreEqual(expectedZero, signals.Count);

        // 第二次：门闩已回滚为 0，重试触发成功且信号仅一次。
        var second = await tool.InvokeAsync(context, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        Assert.IsTrue(second.Success);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, signals.Count);
    }

    /// <summary>
    /// 注册扩展：AddHangUpAiTool + AddAiToolRegistry 后注册表恰好 1 个工具且 TryGet 命中；
    /// 具体类型解析与 IAiTool 解析为同一单例实例。
    /// </summary>
    [TestMethod]
    public void AddHangUpAiTool_RegistersSingletonSharedWithRegistry()
    {
        var signals = new List<AssistantHangUpRequested>();
        var services = new ServiceCollection()
            .AddHangUpAiTool(signals.Add)
            .AddAiToolRegistry();
        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<AiToolRegistry>();
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, registry.Count);

        Assert.IsTrue(registry.TryGet("hang_up", out var tool));

        // 具体类型与接口解析必须是同一实例（供主程序取实例调用 Reset）。
        var concrete = provider.GetRequiredService<HangUpTool>();
        Assert.AreSame(concrete, tool);
    }

    /// <summary>
    /// 重名拒绝：外部工具占用 hang_up 名称时，解析注册表抛 InvalidOperationException 且消息含冲突名。
    /// </summary>
    [TestMethod]
    public void Registry_DuplicateHangUpName_ThrowsOnResolve()
    {
        var services = new ServiceCollection()
            .AddHangUpAiTool(_ => { });

        // 手工登记一个同名 hang_up 的外部适配器工具，模拟名称冲突。
        services.AddSingleton<IAiTool>(new AiToolAdapter<SampleToolArguments>(
            "hang_up",
            "冲突",
            Array.Empty<AiToolParameterMetadata>(),
            SampleToolJsonContext.Default.SampleToolArguments,
            new SampleToolHandler()));
        services.AddAiToolRegistry();
        using var provider = services.BuildServiceProvider();

        // 登记阶段不检查重名，异常应在解析注册表（物化工具集合）时抛出。
        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => provider.GetRequiredService<AiToolRegistry>());
        StringAssert.Contains(exception.Message, "hang_up");
    }
}