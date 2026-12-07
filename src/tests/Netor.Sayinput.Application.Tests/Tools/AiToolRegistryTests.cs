// AiToolRegistry 单元测试：DI 汇总描述、精确查找、空容器、重名拒绝与描述排序。
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Application.Tools;
using System.Text.Json;

namespace Netor.Sayinput.Application.Tests.Tools;

/// <summary>
/// <see cref="AiToolRegistry"/> 的注册与查询行为测试。
/// </summary>
[TestClass]
public sealed class AiToolRegistryTests
{
    /// <summary>
    /// 仅调用注册扩展即可汇总描述：数量、名称、说明与参数 Schema 均就绪。
    /// </summary>
    [TestMethod]
    public void AddSampleAiTools_RegistryAggregatesDescriptor()
    {
        // 只注册示例扩展与注册表，不做其他登记。
        var services = new ServiceCollection()
            .AddSampleAiTools()
            .AddAiToolRegistry();
        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<AiToolRegistry>();

        var expectedCount = 1;
        Assert.AreEqual(expectedCount, registry.Count);

        var descriptor = registry.Descriptors[0];
        var expectedName = "sample_tool";
        Assert.AreEqual(expectedName, descriptor.Name);
        Assert.IsFalse(string.IsNullOrWhiteSpace(descriptor.Description));

        // ParametersJson 必须是合法 JSON 且根为对象（Schema 子集 v1）。
        using var document = JsonDocument.Parse(descriptor.ParametersJson);
        Assert.AreEqual(JsonValueKind.Object, document.RootElement.ValueKind);
    }

    /// <summary>
    /// TryGet 按 Ordinal 精确匹配：命中返回同一描述，大小写不同或未注册名均未命中。
    /// </summary>
    [TestMethod]
    public void TryGet_OrdinalExactMatch_OnlyHitsRegisteredName()
    {
        var services = new ServiceCollection()
            .AddSampleAiTools()
            .AddAiToolRegistry();
        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<AiToolRegistry>();

        // 精确命中：返回的工具描述名称与查询名一致。
        Assert.IsTrue(registry.TryGet("sample_tool", out var tool));
        var expectedName = "sample_tool";
        Assert.AreEqual(expectedName, tool.Descriptor.Name);

        // 大小写不同不命中（Ordinal 语义）。
        Assert.IsFalse(registry.TryGet("SAMPLE_TOOL", out var upper));
        Assert.IsNull(upper);

        // 未注册名不命中。
        Assert.IsFalse(registry.TryGet("nope", out var missing));
        Assert.IsNull(missing);
    }

    /// <summary>
    /// 空容器合法：只登记注册表时数量与描述列表均为 0。
    /// </summary>
    [TestMethod]
    public void Registry_WithoutAnyTool_IsEmpty()
    {
        var services = new ServiceCollection().AddAiToolRegistry();
        using var provider = services.BuildServiceProvider();

        var registry = provider.GetRequiredService<AiToolRegistry>();

        var expectedZero = 0;
        Assert.AreEqual(expectedZero, registry.Count);
        Assert.AreEqual(expectedZero, registry.Descriptors.Count);
    }

    /// <summary>
    /// 重名工具在解析注册表时拒绝：抛 InvalidOperationException 且消息含冲突工具名。
    /// </summary>
    [TestMethod]
    public void Registry_DuplicateToolName_ThrowsOnResolve()
    {
        // 注册两次同名扩展；登记阶段不检查，异常应在解析时抛出。
        var services = new ServiceCollection()
            .AddSampleAiTools()
            .AddSampleAiTools()
            .AddAiToolRegistry();
        using var provider = services.BuildServiceProvider();

        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => provider.GetRequiredService<AiToolRegistry>());

        // 异常消息须包含冲突的工具名，便于定位重复来源。
        StringAssert.Contains(exception.Message, "sample_tool");
    }

    /// <summary>
    /// 描述列表按名称 Ordinal 排序且稳定：与注册顺序无关。
    /// </summary>
    [TestMethod]
    public void Descriptors_AreSortedByNameOrdinal()
    {
        var services = new ServiceCollection();

        // 先注册 sample_tool（字典序靠后），再手工登记 another_tool（字典序靠前）。
        services.AddSampleAiTools();
        services.AddSingleton<IAiTool>(new AiToolAdapter<SampleToolArguments>(
            "another_tool",
            "另一个测试工具",
            Array.Empty<AiToolParameterMetadata>(),
            SampleToolJsonContext.Default.SampleToolArguments,
            new SampleToolHandler()));
        services.AddAiToolRegistry();

        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<AiToolRegistry>();

        // 期望顺序与注册顺序相反：another_tool 在前、sample_tool 在后。
        var expectedNames = new[] { "another_tool", "sample_tool" };
        var actualNames = registry.Descriptors.Select(d => d.Name).ToArray();
        CollectionAssert.AreEqual(expectedNames, actualNames);
    }
}