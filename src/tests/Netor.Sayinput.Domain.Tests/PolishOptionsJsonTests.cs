using System.Text.Json;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// polish.engine 与 4 个线上键的 JSON 往返。键名保持 camelCase，枚举序列化为字符串，
/// 旧配置缺键时回落到 record 默认值（不需要写迁移器）。
/// </summary>
[TestClass]
public sealed class PolishOptionsJsonTests
{
    [TestMethod]
    public void Defaults_AreLocalAndEmpty()
    {
        var options = new PolishOptions();
        Assert.AreEqual(PolishEngineKind.Local, options.Engine);
        Assert.AreEqual("", options.OnlineBaseUrl);
        Assert.AreEqual("", options.OnlineApiKey);
        Assert.AreEqual("gpt-4o-mini", options.OnlineModel);
        Assert.AreEqual(60, options.OnlineTimeoutSeconds);
    }

    [TestMethod]
    public void RoundTrip_KeepsOnlineFields()
    {
        var options = new AppOptions
        {
            Polish = new PolishOptions
            {
                Engine = PolishEngineKind.Online,
                OnlineBaseUrl = "https://api.deepseek.com/v1",
                OnlineApiKey = "sk-test",
                OnlineModel = "deepseek-chat",
                OnlineTimeoutSeconds = 120,
            },
        };

        var json = JsonSerializer.Serialize(options, AppOptionsJsonContext.Default.AppOptions);
        StringAssert.Contains(json, "\"engine\": \"Online\"");
        StringAssert.Contains(json, "\"onlineBaseUrl\": \"https://api.deepseek.com/v1\"");
        StringAssert.Contains(json, "\"onlineTimeoutSeconds\": 120");

        var restored = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions)!;
        Assert.AreEqual(PolishEngineKind.Online, restored.Polish.Engine);
        Assert.AreEqual("https://api.deepseek.com/v1", restored.Polish.OnlineBaseUrl);
        Assert.AreEqual("sk-test", restored.Polish.OnlineApiKey);
        Assert.AreEqual("deepseek-chat", restored.Polish.OnlineModel);
        Assert.AreEqual(120, restored.Polish.OnlineTimeoutSeconds);
    }

    [TestMethod]
    public void MissingKeys_LeaveDefaultOfTypeForConfigServiceToFill()
    {
        const string legacy = """
            { "schemaVersion": 2, "polish": { "enabled": true, "mode": "Deep" } }
            """;

        var restored = JsonSerializer.Deserialize(legacy, AppOptionsJsonContext.Default.AppOptions)!;

        // 源生成器反序列化缺键时给 default(T)，不保留 record 初始化器默认值；
        // 补齐由 JsonAppSettings 合并默认 JSON 完成（07 §2.3），见 JsonAppSettingsTests。
        Assert.AreEqual(PolishEngineKind.Local, restored.Polish.Engine);
        Assert.IsNull(restored.Polish.OnlineBaseUrl);
        Assert.IsNull(restored.Polish.OnlineApiKey);
        Assert.IsNull(restored.Polish.OnlineModel);
        Assert.AreEqual(0, restored.Polish.OnlineTimeoutSeconds);
        Assert.AreEqual("Deep", restored.Polish.Mode);
    }
}
