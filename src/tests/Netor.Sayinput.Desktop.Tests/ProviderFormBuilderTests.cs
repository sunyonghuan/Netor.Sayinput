using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 按 manifest <c>fields[]</c> 通用渲染（05 §5、§5.4）。
/// 断言重点是「不同 manifest 得到不同表单」，且代码里不存在按 providerId 的分支。
/// </summary>
[TestClass]
public sealed class ProviderFormBuilderTests
{
    [TestMethod]
    public void 分组按首次出现顺序且高级单独成组()
    {
        var fields = new ProviderField[]
        {
            Field("endpoint", "连接", order: 10),
            Field("apiKey", "连接", order: 20),
            Field("language", "识别", order: 30),
            Field("debug", null, order: 40, advanced: true),
        };

        var groups = ProviderFormBuilder.Build(fields, Values());

        Assert.AreEqual(3, groups.Count);
        Assert.AreEqual("连接", groups[0].Title);
        Assert.AreEqual("识别", groups[1].Title);
        Assert.AreEqual(ProviderFormBuilder.AdvancedGroupTitle, groups[2].Title);
        Assert.IsTrue(groups[2].IsAdvanced);
        CollectionAssert.AreEqual(
            new[] { "endpoint", "apiKey" },
            groups[0].Rows.Select(row => row.Key).ToArray());
    }

    [TestMethod]
    public void 未声明分组归入通用()
    {
        var fields = new[] { Field("plain", null) };

        var groups = ProviderFormBuilder.Build(fields, Values());

        Assert.AreEqual(1, groups.Count);
        Assert.AreEqual(ProviderFieldRow.DefaultGroup, groups[0].Title);
    }

    [TestMethod]
    public void 组内按order升序且相同order时必填无默认值置顶()
    {
        var fields = new ProviderField[]
        {
            Field("later", "连接", order: 30),
            Field("optional", "连接", order: 20, required: false, hasDefault: true),
            Field("required", "连接", order: 20, required: true, hasDefault: false),
            Field("first", "连接", order: 10),
        };

        var groups = ProviderFormBuilder.Build(fields, Values());

        CollectionAssert.AreEqual(
            new[] { "first", "required", "optional", "later" },
            groups[0].Rows.Select(row => row.Key).ToArray());
    }

    [TestMethod]
    public void 两家供应商得到不同表单()
    {
        var first = ProviderFormBuilder.Build(
            [Field("endpoint", "连接"), Field("apiKey", "连接")],
            Values());
        var second = ProviderFormBuilder.Build(
            [Field("region", "云服务"), Field("modelId", "云服务")],
            Values());

        // 两份 manifest 都是「同组两个字段」，分组数必然相同；差异体现在组标题与字段集合上。
        Assert.AreEqual(1, first.Count);
        Assert.AreEqual(1, second.Count);
        Assert.AreNotEqual(first[0].Title, second[0].Title);
        CollectionAssert.AreNotEqual(
            first.SelectMany(g => g.Rows).Select(r => r.Key).ToArray(),
            second.SelectMany(g => g.Rows).Select(r => r.Key).ToArray());
    }

    [TestMethod]
    public void 默认值按类型填充控件()
    {
        var fields = new ProviderField[]
        {
            Field("text", "通用", type: ProviderFieldType.String, defaultValue: "wss://example"),
            Field("count", "通用", type: ProviderFieldType.Int, defaultValue: 3L),
            Field("enabled", "通用", type: ProviderFieldType.Bool, defaultValue: true),
            Field("words", "通用", type: ProviderFieldType.List, defaultValue: new[] { "a", "b" }),
        };

        var groups = ProviderFormBuilder.Build(fields, Values());
        var rows = groups.SelectMany(g => g.Rows).ToDictionary(r => r.Key, StringComparer.Ordinal);

        Assert.AreEqual("wss://example", rows["text"].Text);
        Assert.AreEqual(3m, rows["count"].Number);

        Assert.IsTrue(rows["enabled"].Flag);
        CollectionAssert.AreEqual(new[] { "a", "b" }, (string[])rows["words"].ReadValue()!);
    }

    [TestMethod]
    public void 枚举默认取首个选项()
    {
        var field = new ProviderField
        {
            Key = "partial",
            Label = "增量模式",
            Type = ProviderFieldType.Enum,
            Constraints = new ProviderFieldConstraints
            {
                Options =
                [
                    new ProviderEnumOption { Value = "snapshot", Label = "快照" },
                    new ProviderEnumOption { Value = "delta", Label = "增量" },
                ],
            },
        };

        var groups = ProviderFormBuilder.Build([field], Values());
        var row = groups[0].Rows[0];

        Assert.IsNotNull(row.Selected);
        Assert.AreEqual("snapshot", row.Selected!.Value);
        Assert.AreEqual("snapshot", row.ReadValue());
    }

    [TestMethod]
    public void 必填但为空的字段校验失败()
    {
        var field = Field("apiKey", "连接", required: true);
        var groups = ProviderFormBuilder.Build([field], Values());
        var row = groups[0].Rows[0];

        Assert.IsFalse(row.Validate());
        Assert.IsTrue(row.HasError);
        Assert.AreEqual("此项必填", row.Error);
    }

    [TestMethod]
    public void 正则约束不匹配时校验失败()
    {
        var field = new ProviderField
        {
            Key = "endpoint",
            Label = "服务地址",
            Type = ProviderFieldType.String,
            Constraints = new ProviderFieldConstraints { Pattern = "^wss?://.+" },
        };

        var groups = ProviderFormBuilder.Build([field], Values());
        var row = groups[0].Rows[0];
        row.Text = "http://example";

        Assert.IsFalse(row.Validate());
        Assert.IsTrue(row.HasError);
    }

    [TestMethod]
    public void 整数越界校验失败()
    {
        var field = new ProviderField
        {
            Key = "timeout",
            Label = "超时",
            Type = ProviderFieldType.Int,
            Constraints = new ProviderFieldConstraints { Min = 1, Max = 10 },
        };

        var groups = ProviderFormBuilder.Build([field], Values());
        var row = groups[0].Rows[0];
        row.Number = 80;

        Assert.IsFalse(row.Validate());
        StringAssert.Contains(row.Error, "10");
    }

    private static Dictionary<string, object?> Values() => new(StringComparer.Ordinal);

    private static ProviderField Field(
        string key,
        string? group,
        ProviderFieldType type = ProviderFieldType.String,
        int? order = null,
        bool required = false,
        bool advanced = false,
        bool hasDefault = false,
        object? defaultValue = null) => new()
        {
            Key = key,
            Label = key,
            Type = type,
            Group = group,
            Order = order,
            Required = required,
            Advanced = advanced,
            Default = hasDefault || defaultValue is not null ? ToElement(defaultValue) : null,
        };

    private static System.Text.Json.JsonElement? ToElement(object? value) => value switch
    {
        null => System.Text.Json.JsonSerializer.SerializeToElement<object?>(null)!,
        string text => System.Text.Json.JsonSerializer.SerializeToElement(text)!,
        long number => System.Text.Json.JsonSerializer.SerializeToElement(number)!,
        bool flag => System.Text.Json.JsonSerializer.SerializeToElement(flag)!,
        string[] items => System.Text.Json.JsonSerializer.SerializeToElement(items)!,
        _ => System.Text.Json.JsonSerializer.SerializeToElement(value)!,
    };
}
