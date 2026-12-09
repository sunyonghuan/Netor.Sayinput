using System.Text.Json;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 助理模式配置节的 JSON 往返（09-配置与槽位契约 §2 / §7.2）。
/// 全部经 <see cref="AppOptionsJsonContext"/> 源生成，不走反射序列化；键名 camelCase。
/// 注意：裸反序列化不补默认（缺节为 null、缺键为类型默认），补缺与回写是 <c>JsonAppSettings.Load()</c> 的职责，
/// 对应用例在 Infrastructure.Tests 的 <c>JsonAppSettingsTests</c>。
/// </summary>
[TestClass]
public sealed class AssistantOptionsJsonTests
{
    [TestMethod]
    public void Defaults_AreDisabledSixSecondsAndFallbackAllowed()
    {
        var options = new AssistantOptions();

        Assert.IsFalse(options.Enabled);
        Assert.AreEqual(6000, options.HangUpTimeoutMs);
        Assert.IsTrue(options.AllowDictationFallback);
    }

    /// <summary>
    /// 源生成反序列化对缺键的引用类型节一律置 null（STJ 既定语义，<c>Ptt</c> 等既有节同理），
    /// 属性初始化器不会在这一步生效。「缺键补默认」是 <c>JsonAppSettings.Load()</c> 里
    /// <c>JsonOptionMerge.Merge(json, DefaultJson())</c> 的职责（契约 §2.4、§5.2），
    /// 对应验证在 <c>JsonAppSettingsTests</c>。本用例锁定裸反序列化的真实边界，防止被误用为配置入口。
    /// </summary>
    [TestMethod]
    public void Deserialize_OnlySchemaVersion_BareDeserializerLeavesAssistantNull()
    {
        const string legacy = """{ "schemaVersion": 2 }""";

        var options = JsonSerializer.Deserialize(legacy, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(options);
        Assert.AreEqual(2, options.SchemaVersion);
        Assert.IsNull(options.Assistant, "裸反序列化不补默认；补缺由 JsonAppSettings.Load 负责");
    }

    [TestMethod]
    public void RoundTrip_ShouldPreserveAllThreeKeys()
    {
        var original = new AppOptions
        {
            Assistant = new AssistantOptions
            {
                Enabled = true,
                HangUpTimeoutMs = 12000,
                AllowDictationFallback = false,
            },
        };

        var json = JsonSerializer.Serialize(original, AppOptionsJsonContext.Default.AppOptions);
        var restored = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(restored);
        Assert.IsNotNull(restored.Assistant);
        Assert.IsTrue(restored.Assistant.Enabled);
        Assert.AreEqual(12000, restored.Assistant.HangUpTimeoutMs);
        Assert.IsFalse(restored.Assistant.AllowDictationFallback);
        Assert.AreEqual(original.Assistant, restored.Assistant);
    }

    [TestMethod]
    public void Serialize_DefaultInstance_ShouldContainCamelCaseAssistantNode()
    {
        var options = new AppOptions();

        var json = JsonSerializer.Serialize(options, AppOptionsJsonContext.Default.AppOptions);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.IsTrue(root.TryGetProperty("assistant", out var assistant), "输出应含 camelCase 的 assistant 节");
        Assert.IsFalse(assistant.TryGetProperty("Enabled", out _), "键名不得使用 PascalCase");
        Assert.IsTrue(assistant.GetProperty("enabled").GetBoolean() is false);
        Assert.AreEqual(6000, assistant.GetProperty("hangUpTimeoutMs").GetInt32());
        Assert.IsTrue(assistant.GetProperty("allowDictationFallback").GetBoolean());
    }

    /// <summary>
    /// 只给部分键时，其余键取类型默认值（<c>int</c> → 0、<c>bool</c> → false），
    /// 同样不是「缺键补默认」——那是 <c>JsonAppSettings.Load()</c> 的职责（契约 §2.4）。
    /// </summary>
    [TestMethod]
    public void Deserialize_OnlyEnabled_BareDeserializerUsesTypeDefaultsForMissingKeys()
    {
        const string json = """{ "schemaVersion": 2, "assistant": { "enabled": true } }""";

        var options = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(options);
        Assert.IsNotNull(options.Assistant);
        Assert.IsTrue(options.Assistant.Enabled);
        Assert.AreEqual(0, options.Assistant.HangUpTimeoutMs, "裸反序列化取类型默认 0，不是 6000");
        Assert.IsFalse(options.Assistant.AllowDictationFallback, "裸反序列化取类型默认 false，不是 true");
    }
}
