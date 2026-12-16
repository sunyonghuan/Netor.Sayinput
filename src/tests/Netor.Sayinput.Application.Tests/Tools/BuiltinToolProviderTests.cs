// BuiltinToolProvider 单元测试：只提供 hang_up，名称与描述与 HangUpTool 一致；注册表支持多来源汇总与跨来源重名拒绝。
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Application.Tools;

namespace Netor.Sayinput.Application.Tests.Tools;

/// <summary>
/// <see cref="BuiltinToolProvider"/> 与注册表多来源汇总的行为测试。
/// </summary>
[TestClass]
public sealed class BuiltinToolProviderTests
{
    [TestMethod]
    public void Tools_ContainsOnlyHangUp_MatchingHangUpToolDescriptor()
    {
        var hangUp = new HangUpTool(_ => { });
        var provider = new BuiltinToolProvider(hangUp);

        var expectedCount = 1;
        Assert.AreEqual(expectedCount, provider.Tools.Count);

        var tool = provider.Tools[0];
        Assert.AreSame(hangUp, tool);
        Assert.AreEqual("hang_up", tool.Descriptor.Name);
        Assert.AreEqual(hangUp.Descriptor.Description, tool.Descriptor.Description);
        Assert.AreEqual(hangUp.Descriptor.ParametersJson, tool.Descriptor.ParametersJson);
        Assert.IsFalse(string.IsNullOrWhiteSpace(tool.Descriptor.Description));
    }

    [TestMethod]
    public void Registry_MultipleProviders_AggregatesTools()
    {
        var sample = new AiToolAdapter<SampleToolArguments>(
            "another_tool", "另一个测试工具", Array.Empty<AiToolParameterMetadata>(),
            SampleToolJsonContext.Default.SampleToolArguments, new SampleToolHandler());
        var registry = new AiToolRegistry(new IAiToolProvider[]
        {
            new BuiltinToolProvider(new HangUpTool(_ => { })),
            new StaticToolProvider(sample),
        });

        var expectedNames = new[] { "another_tool", "hang_up" };
        CollectionAssert.AreEqual(expectedNames, registry.Descriptors.Select(d => d.Name).ToArray());
        Assert.IsTrue(registry.TryGet("hang_up", out _));
        Assert.IsTrue(registry.TryGet("another_tool", out var got));
        Assert.AreSame(sample, got);
    }

    [TestMethod]
    public void Registry_DuplicateNameAcrossProviders_Throws()
    {
        var duplicate = new AiToolAdapter<SampleToolArguments>(
            "hang_up", "冲突", Array.Empty<AiToolParameterMetadata>(),
            SampleToolJsonContext.Default.SampleToolArguments, new SampleToolHandler());

        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => new AiToolRegistry(new IAiToolProvider[]
            {
                new BuiltinToolProvider(new HangUpTool(_ => { })),
                new StaticToolProvider(duplicate),
            }));

        StringAssert.Contains(exception.Message, "hang_up");
    }
}