// AiToolSchemaBuilder 单元测试：完整 Schema 输出、空参数列表与非法元数据拒绝。
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Application.Tools;
using System.Text.Json;

namespace Netor.Sayinput.Application.Tests.Tools;

/// <summary>
/// <see cref="AiToolSchemaBuilder"/> 的单元测试（Schema 子集 v1）。
/// 覆盖：示例参数完整 Schema、空参数列表输出、九类非法元数据抛 <see cref="ArgumentException"/>。
/// </summary>
[TestClass]
public sealed class AiToolSchemaBuilderTests
{
    /// <summary>
    /// 示例参数完整 Schema：根 type=object；properties 键与顺序、required、
    /// 各字段 type/default/约束及非空 description 均与元数据一致。
    /// </summary>
    [TestMethod]
    public void Build_SampleParameters_ProducesFullSchema()
    {
        var json = AiToolSchemaBuilder.Build(SampleToolServiceCollectionExtensions.SampleParameters);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        // 根对象固定 type=object。
        var expectedObjectType = "object";
        Assert.AreEqual(expectedObjectType, root.GetProperty("type").GetString());

        // properties 恰含五个字段，且枚举顺序与元数据列表一致。
        var properties = root.GetProperty("properties");
        string[] expectedPropertyNames = ["title", "durationMinutes", "category", "verbose", "ratio"];
        var actualPropertyNames = new List<string>();
        foreach (var property in properties.EnumerateObject())
        {
            actualPropertyNames.Add(property.Name);
        }

        CollectionAssert.AreEqual(expectedPropertyNames, actualPropertyNames);

        // required 数组恰为 ["title"]。
        string[] expectedRequired = ["title"];
        var actualRequired = ReadStringArray(root.GetProperty("required"));
        CollectionAssert.AreEqual(expectedRequired, actualRequired);

        // title：string，minLength=1、maxLength=100，必填字段不写 default。
        var title = properties.GetProperty("title");
        var expectedStringType = "string";
        Assert.AreEqual(expectedStringType, title.GetProperty("type").GetString());
        var expectedMinLength = 1;
        Assert.AreEqual(expectedMinLength, title.GetProperty("minLength").GetInt32());
        var expectedMaxLength = 100;
        Assert.AreEqual(expectedMaxLength, title.GetProperty("maxLength").GetInt32());
        Assert.IsFalse(title.TryGetProperty("default", out _), "必填字段 title 不应写入 default 键。");

        // durationMinutes：integer，default=30、minimum=1、maximum=1440。
        var duration = properties.GetProperty("durationMinutes");
        var expectedIntegerType = "integer";
        Assert.AreEqual(expectedIntegerType, duration.GetProperty("type").GetString());
        var expectedDurationDefault = 30;
        Assert.AreEqual(expectedDurationDefault, duration.GetProperty("default").GetInt32());
        var expectedDurationMinimum = 1d;
        Assert.AreEqual(expectedDurationMinimum, duration.GetProperty("minimum").GetDouble());
        var expectedDurationMaximum = 1440d;
        Assert.AreEqual(expectedDurationMaximum, duration.GetProperty("maximum").GetDouble());

        // category：string，enum=["work","life"]、default="work"。
        var category = properties.GetProperty("category");
        Assert.AreEqual(expectedStringType, category.GetProperty("type").GetString());
        string[] expectedEnumValues = ["work", "life"];
        var actualEnumValues = ReadStringArray(category.GetProperty("enum"));
        CollectionAssert.AreEqual(expectedEnumValues, actualEnumValues);
        var expectedCategoryDefault = "work";
        Assert.AreEqual(expectedCategoryDefault, category.GetProperty("default").GetString());

        // verbose：boolean，default=false。
        var verbose = properties.GetProperty("verbose");
        var expectedBooleanType = "boolean";
        Assert.AreEqual(expectedBooleanType, verbose.GetProperty("type").GetString());
        var expectedVerboseDefault = false;
        Assert.AreEqual(expectedVerboseDefault, verbose.GetProperty("default").GetBoolean());

        // ratio：number，default=0.5、minimum=0、maximum=1。
        var ratio = properties.GetProperty("ratio");
        var expectedNumberType = "number";
        Assert.AreEqual(expectedNumberType, ratio.GetProperty("type").GetString());
        var expectedRatioDefault = 0.5;
        Assert.AreEqual(expectedRatioDefault, ratio.GetProperty("default").GetDouble());
        var expectedRatioMinimum = 0d;
        Assert.AreEqual(expectedRatioMinimum, ratio.GetProperty("minimum").GetDouble());
        var expectedRatioMaximum = 1d;
        Assert.AreEqual(expectedRatioMaximum, ratio.GetProperty("maximum").GetDouble());

        // 每个字段的 description 均非空。
        foreach (var property in properties.EnumerateObject())
        {
            var description = property.Value.GetProperty("description").GetString();
            Assert.IsFalse(string.IsNullOrWhiteSpace(description), $"字段「{property.Name}」的 description 不得为空。");
        }
    }

    /// <summary>
    /// 空参数列表合法：输出 type=object 与空 properties，且省略 required 键。
    /// </summary>
    [TestMethod]
    public void Build_EmptyParameters_ProducesObjectWithoutRequired()
    {
        var json = AiToolSchemaBuilder.Build(Array.Empty<AiToolParameterMetadata>());
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var expectedObjectType = "object";
        Assert.AreEqual(expectedObjectType, root.GetProperty("type").GetString());

        // properties 存在且为空对象。
        var properties = root.GetProperty("properties");
        Assert.AreEqual(JsonValueKind.Object, properties.ValueKind);
        var hasAnyProperty = false;
        foreach (var _ in properties.EnumerateObject())
        {
            hasAnyProperty = true;
        }

        Assert.IsFalse(hasAnyProperty, "空参数列表的 properties 应为空对象。");

        // 无必填字段时不写 required 键。
        Assert.IsFalse(root.TryGetProperty("required", out _), "空参数列表不应写入 required 键。");
    }

    /// <summary>非法字段名：首字母大写（非 camelCase）应被拒绝。</summary>
    [TestMethod]
    public void Build_PascalCaseName_ThrowsArgumentException()
    {
        Assert.ThrowsExactly<ArgumentException>(() => AiToolSchemaBuilder.Build(
            [new("Title", AiToolParameterKind.String, "描述", Required: false)]));
    }

    /// <summary>非法元数据：两条同名字段应被拒绝。</summary>
    [TestMethod]
    public void Build_DuplicateName_ThrowsArgumentException()
    {
        Assert.ThrowsExactly<ArgumentException>(() => AiToolSchemaBuilder.Build(
            [
                new("title", AiToolParameterKind.String, "描述", Required: false),
                new("title", AiToolParameterKind.String, "描述", Required: false),
            ]));
    }

    /// <summary>非法元数据：Required=true 时 Default 必须为 null。</summary>
    [TestMethod]
    public void Build_RequiredWithDefault_ThrowsArgumentException()
    {
        Assert.ThrowsExactly<ArgumentException>(() => AiToolSchemaBuilder.Build(
            [new("title", AiToolParameterKind.String, "描述", Required: true, Default: "x")]));
    }

    /// <summary>非法元数据：Integer 的 Default 传字符串（类型不匹配）应被拒绝。</summary>
    [TestMethod]
    public void Build_IntegerWithStringDefault_ThrowsArgumentException()
    {
        Assert.ThrowsExactly<ArgumentException>(() => AiToolSchemaBuilder.Build(
            [new("title", AiToolParameterKind.Integer, "描述", Required: false, Default: "30")]));
    }

    /// <summary>非法元数据：EnumValues 仅适用于 String，用于 Integer 应被拒绝。</summary>
    [TestMethod]
    public void Build_EnumValuesOnInteger_ThrowsArgumentException()
    {
        Assert.ThrowsExactly<ArgumentException>(() => AiToolSchemaBuilder.Build(
            [new("title", AiToolParameterKind.Integer, "描述", Required: false, EnumValues: ["a"])]));
    }

    /// <summary>非法元数据：Minimum 大于 Maximum 应被拒绝。</summary>
    [TestMethod]
    public void Build_MinimumGreaterThanMaximum_ThrowsArgumentException()
    {
        Assert.ThrowsExactly<ArgumentException>(() => AiToolSchemaBuilder.Build(
            [new("title", AiToolParameterKind.Integer, "描述", Required: false, Minimum: 10, Maximum: 1)]));
    }

    /// <summary>非法元数据：MinLength 为负应被拒绝。</summary>
    [TestMethod]
    public void Build_NegativeMinLength_ThrowsArgumentException()
    {
        Assert.ThrowsExactly<ArgumentException>(() => AiToolSchemaBuilder.Build(
            [new("title", AiToolParameterKind.String, "描述", Required: false, MinLength: -1)]));
    }

    /// <summary>非法元数据：MinLength 大于 MaxLength 应被拒绝。</summary>
    [TestMethod]
    public void Build_MinLengthGreaterThanMaxLength_ThrowsArgumentException()
    {
        Assert.ThrowsExactly<ArgumentException>(() => AiToolSchemaBuilder.Build(
            [new("title", AiToolParameterKind.String, "描述", Required: false, MinLength: 5, MaxLength: 2)]));
    }

    /// <summary>非法元数据：EnumValues 非 null 但为空列表应被拒绝。</summary>
    [TestMethod]
    public void Build_EmptyEnumValues_ThrowsArgumentException()
    {
        Assert.ThrowsExactly<ArgumentException>(() => AiToolSchemaBuilder.Build(
            [new("title", AiToolParameterKind.String, "描述", Required: false, EnumValues: Array.Empty<string>())]));
    }

    /// <summary>
    /// 读取 JSON 字符串数组为 string[]，供 CollectionAssert 顺序比较。
    /// </summary>
    private static string[] ReadStringArray(JsonElement array)
    {
        var values = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            values.Add(item.GetString()!);
        }

        return values.ToArray();
    }
}