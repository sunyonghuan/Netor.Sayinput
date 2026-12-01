using System.Text.Json;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Tests.Providers;

/// <summary>
/// <c>provider.active.asr</c> 的 JSON 往返（07 §2.2、AGENTS.md §6.1 的源生成要求）。
/// 键名小驼峰、缺键取默认、未知槽位键保留。
/// </summary>
[TestClass]
public sealed class ProviderOptionsJsonTests
{
    [TestMethod]
    public void 往返保留选中的供应商()
    {
        var options = new AppOptions
        {
            Provider = new ProviderOptions().WithActive(ProviderSlot.Asr, "echo"),
        };

        var json = JsonSerializer.Serialize(options, AppOptionsJsonContext.Default.AppOptions);
        var restored = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(restored);
        Assert.AreEqual("echo", restored.Provider.ActiveFor(ProviderSlot.Asr));
        StringAssert.Contains(json, "\"provider\"");
        StringAssert.Contains(json, "\"active\"");
        StringAssert.Contains(json, "\"asr\"");
    }

    [TestMethod]
    public void 缺provider键时暂为null由配置服务补齐()
    {
        // 源生成器缺键时 init 属性为 default(T)（AppOptionsSerializationTests.Deserialize_MissingKeys_* 已锁定），
        // 所以纯反序列化不会得到 ProviderOptions 实例；补齐由配置服务负责（07 §2.3），
        // JsonAppSettingsTests.Ctor_LegacyProviderSection_ShouldFillActiveSlot 覆盖补齐结果。
        const string json = """
            { "schemaVersion": 2 }
            """;

        var restored = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(restored);
        Assert.IsNull(restored.Provider);
    }

    [TestMethod]
    public void 旧配置里的空active对象不报错()
    {
        const string json = """
            { "provider": { "active": {} } }
            """;

        var restored = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(restored);
        Assert.IsNotNull(restored.Provider);
        Assert.AreEqual(string.Empty, restored.Provider.ActiveFor(ProviderSlot.Asr));
    }

    [TestMethod]
    public void 未知槽位键原样保留()
    {
        const string json = """
            { "provider": { "active": { "asr": "echo", "tts": "some-tts" } } }
            """;

        var restored = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(restored);
        Assert.AreEqual("echo", restored.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual("some-tts", restored.Provider.Active["tts"]);
    }

    [TestMethod]
    public void 选供应商不改变asr引擎默认值()
    {
        var options = new AppOptions
        {
            Provider = new ProviderOptions().WithActive(ProviderSlot.Asr, "echo"),
        };

        // 02 §12 第 10 条：不选 Provider 引擎时行为不变。
        Assert.AreEqual(AsrEngineKind.InProcess, options.Asr.Engine);
    }
}
