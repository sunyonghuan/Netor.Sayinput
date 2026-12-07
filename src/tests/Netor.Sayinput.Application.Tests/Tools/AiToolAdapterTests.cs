// AiToolAdapter 单元测试：参数绑定、默认值补写、校验拒绝路径与处理器结果透传。
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Application.Tools;

namespace Netor.Sayinput.Application.Tests.Tools;

/// <summary>
/// <see cref="AiToolAdapter{TArguments}"/> 的绑定与校验行为测试（基于示例工具夹具）。
/// 验收核心：省略可选参数应用元数据默认值；任何无效参数都不得进入处理器。
/// </summary>
[TestClass]
public sealed class AiToolAdapterTests
{
    /// <summary>测试统一使用的调用上下文；用于断言处理器收到同一引用。</summary>
    private static readonly AiToolCallContext Context = new("s1", "r1", "c1");

    /// <summary>
    /// 最小合法调用：只给必填 title，全部可选字段按元数据默认值补写，上下文原样传递。
    /// </summary>
    [TestMethod]
    public void Invoke_MinimalValid_AppliesDefaults()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter, """{"title":"开会"}""");

        Assert.IsTrue(result.Success);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, handler.InvocationCount);

        Assert.IsNotNull(handler.LastArguments);
        var expectedTitle = "开会";
        Assert.AreEqual(expectedTitle, handler.LastArguments.Title);
        AssertDefaults(handler.LastArguments);

        // 上下文必须是传入的同一实例（引用相等）。
        Assert.AreSame(Context, handler.LastContext);
    }

    /// <summary>
    /// 可选字段显式 null：语义等同省略，全部按默认值补写。
    /// </summary>
    [TestMethod]
    public void Invoke_ExplicitNullOptionals_AppliesDefaults()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter,
            """{"title":"x","durationMinutes":null,"category":null,"verbose":null,"ratio":null}""");

        Assert.IsTrue(result.Success);
        Assert.IsNotNull(handler.LastArguments);
        AssertDefaults(handler.LastArguments);
    }

    /// <summary>
    /// 全字段显式合法：处理器收到显式值，不套默认值。
    /// </summary>
    [TestMethod]
    public void Invoke_AllFieldsExplicit_UsesExplicitValues()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter,
            """{"title":"x","durationMinutes":60,"category":"life","verbose":true,"ratio":0.25}""");

        Assert.IsTrue(result.Success);
        Assert.IsNotNull(handler.LastArguments);

        var expectedTitle = "x";
        Assert.AreEqual(expectedTitle, handler.LastArguments.Title);
        var expectedDuration = 60;
        Assert.AreEqual(expectedDuration, handler.LastArguments.DurationMinutes);
        var expectedCategory = "life";
        Assert.AreEqual(expectedCategory, handler.LastArguments.Category);
        Assert.IsTrue(handler.LastArguments.Verbose);
        var expectedRatio = 0.25;
        Assert.AreEqual(expectedRatio, handler.LastArguments.Ratio);
    }

    /// <summary>
    /// 空字节视为空对象 {}：缺少必填 title，拒绝且不进入处理器。
    /// </summary>
    [TestMethod]
    public void Invoke_EmptyBytes_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = adapter.InvokeAsync(Context, ReadOnlyMemory<byte>.Empty, CancellationToken.None)
            .AsTask().GetAwaiter().GetResult();

        AssertInvalid(result, handler, "title");
    }

    /// <summary>
    /// 缺必填字段 {}：拒绝，错误说明含字段名 title。
    /// </summary>
    [TestMethod]
    public void Invoke_MissingRequired_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter, "{}");

        AssertInvalid(result, handler, "title");
    }

    /// <summary>
    /// 必填字段显式 null：拒绝，不进入处理器。
    /// </summary>
    [TestMethod]
    public void Invoke_RequiredExplicitNull_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter, """{"title":null}""");

        AssertInvalid(result, handler, "title");
    }

    /// <summary>
    /// 未知字段：拒绝，错误说明含未知字段名。
    /// </summary>
    [TestMethod]
    public void Invoke_UnknownField_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter, """{"title":"x","unknown":1}""");

        AssertInvalid(result, handler, "unknown");
    }

    /// <summary>
    /// 整数字段传字符串：类型不匹配，拒绝。
    /// </summary>
    [TestMethod]
    public void Invoke_WrongTypeInteger_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter, """{"title":"x","durationMinutes":"30"}""");

        AssertInvalid(result, handler, "durationMinutes");
    }

    /// <summary>
    /// 整数字段拒绝小数：1.5 不是合法整数。
    /// </summary>
    [TestMethod]
    public void Invoke_IntegerRejectsFraction_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter, """{"title":"x","durationMinutes":1.5}""");

        AssertInvalid(result, handler, "durationMinutes");
    }

    /// <summary>
    /// 整数范围校验：0 与 1441 越界拒绝；下边界 1 合法通过。
    /// </summary>
    [TestMethod]
    public void Invoke_IntegerRange_RejectsOutOfBounds_AcceptsBoundary()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        // 低于下限与高于上限均拒绝，处理器始终未被调用。
        AssertInvalid(Invoke(adapter, """{"title":"x","durationMinutes":0}"""), handler, "durationMinutes");
        AssertInvalid(Invoke(adapter, """{"title":"x","durationMinutes":1441}"""), handler, "durationMinutes");

        // 下边界 1 合法：进入处理器并收到显式值。
        var result = Invoke(adapter, """{"title":"x","durationMinutes":1}""");
        Assert.IsTrue(result.Success);
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, handler.InvocationCount);
        Assert.IsNotNull(handler.LastArguments);
        var expectedDuration = 1;
        Assert.AreEqual(expectedDuration, handler.LastArguments.DurationMinutes);
    }

    /// <summary>
    /// 枚举字段传非允许值：拒绝。
    /// </summary>
    [TestMethod]
    public void Invoke_NonEnumValue_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter, """{"title":"x","category":"other"}""");

        AssertInvalid(result, handler, "category");
    }

    /// <summary>
    /// 字符串长度违规：title 空串小于 minLength 1，拒绝。
    /// </summary>
    [TestMethod]
    public void Invoke_TitleTooShort_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter, """{"title":""}""");

        AssertInvalid(result, handler, "title");
    }

    /// <summary>
    /// 数值字段越界：ratio 1.5 大于上限 1，拒绝。
    /// </summary>
    [TestMethod]
    public void Invoke_RatioOutOfRange_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter, """{"title":"x","ratio":1.5}""");

        AssertInvalid(result, handler, "ratio");
    }

    /// <summary>
    /// 布尔字段传字符串："true" 不是 JSON 布尔，拒绝。
    /// </summary>
    [TestMethod]
    public void Invoke_BooleanWrongType_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        var result = Invoke(adapter, """{"title":"x","verbose":"true"}""");

        AssertInvalid(result, handler, "verbose");
    }

    /// <summary>
    /// 非法 JSON 文本与根数组：均拒绝，处理器不被调用。
    /// </summary>
    [TestMethod]
    public void Invoke_MalformedJsonOrNonObjectRoot_InvalidArguments()
    {
        var handler = new SampleToolHandler();
        var adapter = CreateAdapter(handler);

        AssertInvalid(Invoke(adapter, "not json"), handler);
        AssertInvalid(Invoke(adapter, "[1]"), handler);
    }

    /// <summary>
    /// 处理器抛普通异常：转 ExecutionFailed 失败结果，错误说明含原异常消息。
    /// </summary>
    [TestMethod]
    public async Task Invoke_HandlerThrows_ReturnsExecutionFailed()
    {
        var handler = new SampleToolHandler
        {
            Behavior = _ => throw new InvalidOperationException("boom"),
        };
        var adapter = CreateAdapter(handler);

        var result = await adapter.InvokeAsync(Context, Encoding.UTF8.GetBytes("""{"title":"x"}"""), CancellationToken.None);

        Assert.IsFalse(result.Success);
        var expectedKind = AiToolErrorKind.ExecutionFailed;
        Assert.AreEqual(expectedKind, result.ErrorKind);
        Assert.IsNull(result.ResultJson);
        Assert.IsNotNull(result.Error);
        StringAssert.Contains(result.Error, "boom");
        var expectedCount = 1;
        Assert.AreEqual(expectedCount, handler.InvocationCount);
    }

    /// <summary>
    /// 处理器抛 OperationCanceledException：原样向上传播，不吞成失败结果。
    /// </summary>
    [TestMethod]
    public async Task Invoke_HandlerCanceled_PropagatesOperationCanceledException()
    {
        var handler = new SampleToolHandler
        {
            Behavior = _ => throw new OperationCanceledException(),
        };
        var adapter = CreateAdapter(handler);

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            await adapter.InvokeAsync(Context, Encoding.UTF8.GetBytes("""{"title":"x"}"""), CancellationToken.None));
    }

    /// <summary>
    /// 处理器返回失败结果：适配器原样透传同一实例，不改写类别与说明。
    /// </summary>
    [TestMethod]
    public async Task Invoke_HandlerFailResult_PassesThrough()
    {
        var expected = AiToolResult.Fail(AiToolErrorKind.ExecutionFailed, "custom");
        var handler = new SampleToolHandler
        {
            Behavior = _ => expected,
        };
        var adapter = CreateAdapter(handler);

        var result = await adapter.InvokeAsync(Context, Encoding.UTF8.GetBytes("""{"title":"x"}"""), CancellationToken.None);

        Assert.AreSame(expected, result);
    }

    /// <summary>构造示例工具适配器：直接 new，不走 DI。</summary>
    private static AiToolAdapter<SampleToolArguments> CreateAdapter(SampleToolHandler handler) =>
        new("sample_tool",
            "测试工具",
            SampleToolServiceCollectionExtensions.SampleParameters,
            SampleToolJsonContext.Default.SampleToolArguments,
            handler);

    /// <summary>把 JSON 文本编码为 UTF-8 字节并同步等待调用结果（测试内无死锁风险）。</summary>
    private static AiToolResult Invoke(AiToolAdapter<SampleToolArguments> adapter, string json) =>
        adapter.InvokeAsync(Context, Encoding.UTF8.GetBytes(json), CancellationToken.None)
            .AsTask().GetAwaiter().GetResult();

    /// <summary>断言可选字段全部为元数据默认值：30 / work / false / 0.5。</summary>
    private static void AssertDefaults(SampleToolArguments arguments)
    {
        var expectedDuration = 30;
        Assert.AreEqual(expectedDuration, arguments.DurationMinutes);
        var expectedCategory = "work";
        Assert.AreEqual(expectedCategory, arguments.Category);
        Assert.IsFalse(arguments.Verbose);
        var expectedRatio = 0.5;
        Assert.AreEqual(expectedRatio, arguments.Ratio);
    }

    /// <summary>断言 InvalidArguments 拒绝路径：失败、无结果 JSON、处理器零调用，错误说明含指定片段。</summary>
    private static void AssertInvalid(AiToolResult result, SampleToolHandler handler, string? expectedFragment = null)
    {
        Assert.IsFalse(result.Success);
        var expectedKind = AiToolErrorKind.InvalidArguments;
        Assert.AreEqual(expectedKind, result.ErrorKind);
        Assert.IsNull(result.ResultJson);
        var expectedCount = 0;
        Assert.AreEqual(expectedCount, handler.InvocationCount);
        Assert.IsNotNull(result.Error);
        if (expectedFragment is not null)
        {
            StringAssert.Contains(result.Error, expectedFragment);
        }
    }
}