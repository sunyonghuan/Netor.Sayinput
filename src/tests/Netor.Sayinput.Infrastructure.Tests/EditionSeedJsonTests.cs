using System.Text.Json;
using System.Text.Json.Nodes;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;
namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// edition.json 的首启种子只写「与默认值不同的部分」，缺的键必须由默认值补齐。
/// <para>
/// 这条不成立会出严重故障：<c>AppOptions.Paths</c> 为 null 时，组合根解析日志目录直接空引用崩溃，
/// 且崩在写第一条日志之前，用户只看到闪退、日志里一个字都没有。实测踩过一次，
/// 症状就是线上卷首次启动立即退出。
/// </para>
/// <para>
/// 根因是 <c>AppOptions</c> 的属性初始化器（<c>= new()</c>）在 <b>反序列化缺键时不生效</b>，
/// 拿到的是 null 而不是默认实例。所以种子必须走「深合并 + 反序列化」，
/// 与 config.json 加载路径同一条。
/// </para>
/// </summary>
[TestClass]
public sealed class EditionSeedJsonTests
{
    private const string PartialSeed = """
    {
      "edition": "online",
      "displayName": "线上版",
      "options": {
        "asr": { "engine": "Provider", "warmupOnStart": true, "allowLocalFallback": false },
        "polish": { "engine": "Online", "onlineBaseUrl": "", "onlineApiKey": "", "onlineModel": "gpt-4o-mini" },
        "provider": { "active": { "asr": "qianwen-asr" } }
      }
    }
    """;

    private static AppOptions MergeThenDeserialize(string json)
    {
        var seed = (JsonObject)JsonNode.Parse(json)!;
        var defaults = JsonSerializer.SerializeToNode(new AppOptions(), AppOptionsJson.Context.AppOptions)!.AsObject();
        var merged = JsonOptionMerge.Merge(seed["options"]!.AsObject(), defaults);
        return JsonSerializer.Deserialize(merged.ToJsonString(AppOptionsJson.Options), AppOptionsJson.Context.AppOptions)!;
    }

    [TestMethod]
    public void RawDeserialize_OfPartialSeed_LeavesNestedOptionsNull()
    {
        // 这是必须避开的写法，锁死它，防止有人「简化」成直接反序列化。
        var raw = JsonSerializer.Deserialize(PartialSeed, AppOptionsJson.Context.EditionProfile)!.Options;

        Assert.IsNull(raw.Paths, "直接反序列化缺键得到 null，正是线上卷首启闪退的成因");
        Assert.IsNull(raw.Audio);
        Assert.AreEqual(0, raw.SchemaVersion, "int 缺键得 0，同理不能直接用");
    }

    [TestMethod]
    public void MergeThenDeserialize_ShouldKeepDefaultNestedOptions()
    {
        var options = MergeThenDeserialize(PartialSeed);

        Assert.IsNotNull(options.Paths);
        Assert.IsNotNull(options.Audio);
        Assert.IsNotNull(options.Ptt);
        Assert.IsNotNull(options.Ui);
        Assert.IsNotNull(options.Update);
        Assert.IsNotNull(options.Reminder);
        Assert.AreEqual("logs", options.Paths.LogDir);
        Assert.AreEqual(2, options.SchemaVersion, "schemaVersion 缺键必须是当前版本号，否则会触发无谓迁移");
    }

    [TestMethod]
    public void MergeThenDeserialize_ShouldStillApplySeedValues()
    {
        var options = MergeThenDeserialize(PartialSeed);
        Assert.AreEqual("qianwen-asr", options.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.IsFalse(options.Asr.AllowLocalFallback);
        Assert.AreEqual(PolishEngineKind.Online, options.Polish.Engine);
        Assert.AreEqual(AsrEngineKind.InProcess, new AppOptions().Asr.Engine, "对照组：裸默认仍是进程内");
    }

    [TestMethod]
    public void Merge_ShouldNotLetDefaultsOverrideUserValues()
    {
        var user = (JsonObject)JsonNode.Parse("""{ "paths": { "logDir": "mylogs" } }""")!;
        var defaults = JsonSerializer.SerializeToNode(new AppOptions(), AppOptionsJson.Context.AppOptions)!.AsObject();

        var merged = JsonOptionMerge.Merge(user, defaults);

        Assert.AreEqual("mylogs", merged["paths"]!["logDir"]!.GetValue<string>(), "用户值优先，默认只补空");
        Assert.AreEqual("history", merged["paths"]!["historyDir"]!.GetValue<string>());
    }

    [TestMethod]
    public void FullDefaults_ShouldRoundTrip()
    {
        var json = JsonSerializer.Serialize(new AppOptions(), AppOptionsJson.Context.AppOptions);
        var back = JsonSerializer.Deserialize(json, AppOptionsJson.Context.AppOptions);

        Assert.IsNotNull(back);
        Assert.AreEqual(2, back.SchemaVersion);
        Assert.IsNotNull(back.Paths);
        Assert.AreEqual("logs", back.Paths.LogDir);
    }
}
