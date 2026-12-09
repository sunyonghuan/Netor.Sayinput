using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class JsonAppSettingsTests
{
    private string _directory = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sayinput-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string ConfigPath => Path.Combine(_directory, "config.json");

    private JsonAppSettings Create(IReadOnlyList<IConfigMigrator>? migrators = null) =>
        new(ConfigPath, migrators ?? [new V1ToV2ConfigMigrator()], NullLogger<JsonAppSettings>.Instance);

    /// <summary>模拟程序引导阶段那次预读：不带文件日志，也不改盘。</summary>
    private JsonAppSettings CreateBootstrap() =>
        new(ConfigPath, [new V1ToV2ConfigMigrator()], NullLogger<JsonAppSettings>.Instance, repairOnLoad: false);

    [TestMethod]
    public void Ctor_MissingFile_ShouldWriteDefaults()
    {
        var settings = Create();

        Assert.IsTrue(File.Exists(ConfigPath), "首次运行应写入默认配置");
        Assert.AreEqual(2, settings.Current.SchemaVersion);
        Assert.AreEqual(InputMode.PushToTalk, settings.Current.InputMode);
    }

    [TestMethod]
    public void Ctor_MissingKey_ShouldFillDefaultAndPreserveUserValue()
    {
        File.WriteAllText(ConfigPath, "{\"schemaVersion\":2,\"autostart\":true}");

        var settings = Create();

        Assert.IsTrue(settings.Current.Autostart, "用户值应保留");
        Assert.IsTrue(settings.Current.TtsEnabled, "缺失键应回填默认值");

        var json = File.ReadAllText(ConfigPath);
        Assert.IsTrue(json.Contains("\"ttsEnabled\"", StringComparison.Ordinal), "新增项应补写回盘");
    }

    [TestMethod]
    public void Ctor_InvalidJson_ShouldBackupBadAndUseDefaults()
    {
        File.WriteAllText(ConfigPath, "{ not valid json ");

        var settings = Create();

        Assert.AreEqual(2, settings.Current.SchemaVersion);
        Assert.IsTrue(File.Exists(Path.Combine(_directory, "config.bad.json")), "损坏配置应备份为 config.bad.json");
    }

    [TestMethod]
    public void Ctor_V1Config_ShouldMigrateToV2()
    {
        File.WriteAllText(ConfigPath, "{\"input_mode\":\"voice_wake\",\"ptt_keep_model\":false}");

        var settings = Create();

        Assert.AreEqual(InputMode.VoiceWake, settings.Current.InputMode);
        Assert.IsFalse(settings.Current.Ptt.KeepModel);
        Assert.AreEqual(2, settings.Current.SchemaVersion);
    }

    [TestMethod]
    public void Ctor_MissingStreamingPreview_ShouldFillDefault()
    {
        // 老版本 config.json 没有 asr.streamingPreview。缺失键必须回填默认值（true），
        // 否则老用户升级后会莫名其妙地被关掉实时预览。
        File.WriteAllText(ConfigPath, "{\"schemaVersion\":2,\"asr\":{\"engine\":\"InProcess\"}}");

        var settings = Create();

        Assert.IsTrue(settings.Current.Asr.StreamingPreview, "缺失键应回填默认开启");
        Assert.IsTrue(settings.Current.Asr.AllowLocalFallback, "相邻的既有开关也仍按默认值回填");
    }

    [TestMethod]
    public void Ctor_StreamingPreviewOff_ShouldRespectUserValue()
    {
        File.WriteAllText(ConfigPath, "{\"schemaVersion\":2,\"asr\":{\"streamingPreview\":false}}");

        var settings = Create();

        Assert.IsFalse(settings.Current.Asr.StreamingPreview, "用户主动关掉的值不能被回填覆盖");
    }

    [TestMethod]
    public void Ctor_NewerVersion_ShouldThrow()
    {
        File.WriteAllText(ConfigPath, "{\"schemaVersion\":99}");

        Assert.ThrowsExactly<InvalidOperationException>(() => Create());
    }

    [TestMethod]
    public async Task SaveAsync_ShouldPersistAndReload()
    {
        var settings = Create();
        var next = settings.Current with { Autostart = true };

        await settings.SaveAsync(next, CancellationToken.None);

        var json = File.ReadAllText(ConfigPath);
        Assert.IsTrue(json.Contains("\"autostart\": true", StringComparison.Ordinal), "应 camelCase + 2 空格缩进序列化");

        settings.Reload();
        Assert.IsTrue(settings.Current.Autostart);
    }

    [TestMethod]
    public async Task ConfigSerialization_ShouldPreserveChineseAndNestedValues()
    {
        var settings = Create();
        var next = settings.Current with
        {
            Autostart = true,
            Paths = settings.Current.Paths with { RemindersFile = "提醒.json" },
        };

        await settings.SaveAsync(next, CancellationToken.None);

        var json = File.ReadAllText(ConfigPath);
        Assert.IsTrue(json.Contains("提醒.json", StringComparison.Ordinal), "中文路径不得转义");
        Assert.IsTrue(json.Contains("\"paths\"", StringComparison.Ordinal), "嵌套属性应使用 camelCase");
        var restored = settings.Reload();
        Assert.IsTrue(restored.Autostart);
        Assert.AreEqual("提醒.json", restored.Paths.RemindersFile);
    }

    [TestMethod]
    public void Ctor_MissingKey_ShouldPreserveUnknownJsonWhenWritingDefaults()
    {
        File.WriteAllText(ConfigPath, "{\"schemaVersion\":2,\"unknown\":{\"label\":\"自定义\",\"items\":[1,true]}}");

        _ = Create();

        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        var unknown = document.RootElement.GetProperty("unknown");
        Assert.AreEqual("自定义", unknown.GetProperty("label").GetString());
        Assert.AreEqual(1, unknown.GetProperty("items")[0].GetInt32());
        Assert.IsTrue(unknown.GetProperty("items")[1].GetBoolean());
    }

    [TestMethod]
    public async Task SaveAsync_ShouldPreserveUnknownJson()
    {
        File.WriteAllText(ConfigPath, "{\"schemaVersion\":2,\"unknown\":{\"label\":\"保留\"}}");
        var settings = Create();

        await settings.SaveAsync(settings.Current with { Autostart = true }, CancellationToken.None);

        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        Assert.AreEqual("保留", document.RootElement.GetProperty("unknown").GetProperty("label").GetString());
        Assert.IsTrue(document.RootElement.GetProperty("autostart").GetBoolean());
    }


    [TestMethod]
    public void Ctor_LegacyPolishSection_ShouldFillOnlineKeysFromDefaults()
    {
        // 旧配置只写了 polish.enabled / mode：线上整理的 5 个键必须被补齐成默认值，
        // 否则重启后 Engine 为 Local 却带着 null 的地址与模型。
        File.WriteAllText(ConfigPath, "{\"schemaVersion\":2,\"polish\":{\"enabled\":true,\"mode\":\"Deep\"}}");

        var settings = Create();

        Assert.AreEqual(PolishEngineKind.Local, settings.Current.Polish.Engine);
        Assert.AreEqual("", settings.Current.Polish.OnlineBaseUrl);
        Assert.AreEqual("", settings.Current.Polish.OnlineApiKey);
        Assert.AreEqual("gpt-4o-mini", settings.Current.Polish.OnlineModel);
        Assert.AreEqual(60, settings.Current.Polish.OnlineTimeoutSeconds);
    }

    [TestMethod]
    public void Ctor_LegacyProviderSection_ShouldFillActiveSlot()
    {
        // 旧配置没有 provider 对象：必须补齐成 provider.active.asr = ""（不选供应商），
        // 否则设置页与识别引擎分支读到 null 的 ProviderOptions。
        File.WriteAllText(ConfigPath, "{\"schemaVersion\":2,\"asr\":{\"engine\":\"InProcess\"}}");

        var settings = Create();

        Assert.IsNotNull(settings.Current.Provider);
        Assert.AreEqual(string.Empty, settings.Current.Provider.ActiveFor(ProviderSlot.Asr));

        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        var active = document.RootElement.GetProperty("provider").GetProperty("active");
        Assert.AreEqual(string.Empty, active.GetProperty("asr").GetString());
    }

    [TestMethod]
    public void Ctor_StaleProviderSelection_ShouldBeClearedOnLoad()
    {
        // 脏值：引擎已改回进程内，provider.active.asr 还留着「mosslive」。
        // 这份残留不会被任何代码读到，却会让读配置的人以为仍走供应商，启动时直接清掉。
        File.WriteAllText(
            ConfigPath,
            "{\"schemaVersion\":2,\"asr\":{\"engine\":\"InProcess\"},\"provider\":{\"active\":{\"asr\":\"mosslive\"}}}");

        var settings = Create();

        Assert.AreEqual(string.Empty, settings.Current.Provider.ActiveFor(ProviderSlot.Asr));

        // 必须落盘：只在内存里清，下次启动还得再清一次。
        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        Assert.AreEqual(
            string.Empty,
            document.RootElement.GetProperty("provider").GetProperty("active").GetProperty("asr").GetString());
    }

    [TestMethod]
    public void Ctor_ProviderEngineSelection_ShouldBeKeptOnLoad()
    {
        // 对照组：引擎就是供应商时这条选择有实际作用，清理必须放过它。
        File.WriteAllText(
            ConfigPath,
            "{\"schemaVersion\":2,\"asr\":{\"engine\":\"Provider\"},\"provider\":{\"active\":{\"asr\":\"mosslive\"}}}");

        var settings = Create();

        Assert.AreEqual("mosslive", settings.Current.Provider.ActiveFor(ProviderSlot.Asr));
    }

    [TestMethod]
    public async Task SaveAsync_StaleProviderSelection_ShouldBeCleared()
    {
        // 用户在设置页把引擎从供应商改回进程内：保存时把选择一并清掉，
        // 否则写进文件的仍是一条永不生效的选择。
        var settings = Create();
        var stale = settings.Current with
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.InProcess },
            Provider = new ProviderOptions().WithActive(ProviderSlot.Asr, "mosslive"),
        };

        await settings.SaveAsync(stale, CancellationToken.None);

        Assert.AreEqual(string.Empty, settings.Current.Provider.ActiveFor(ProviderSlot.Asr), "内存快照应同步清理");

        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        Assert.AreEqual(
            string.Empty,
            document.RootElement.GetProperty("provider").GetProperty("active").GetProperty("asr").GetString());
    }

    [TestMethod]
    public void Ctor_BootstrapRead_ShouldNotRewriteStaleSelection()
    {
        // 程序引导阶段用 NullLogger 预读一次（只为拿日志目录）。那里的 logger 是空实现，
        // 若让它改盘，用户配置被改却没有任何日志痕迹——自愈必须留给带真实 logger 的实例。
        const string original =
            "{\"schemaVersion\":2,\"asr\":{\"engine\":\"InProcess\"},\"provider\":{\"active\":{\"asr\":\"mosslive\"}}}";
        File.WriteAllText(ConfigPath, original);

        var settings = CreateBootstrap();

        // 内存里照样是脏值：引导预读不负责清理，只负责读。
        Assert.AreEqual("mosslive", settings.Current.Provider.ActiveFor(ProviderSlot.Asr));

        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        Assert.AreEqual(
            "mosslive",
            document.RootElement.GetProperty("provider").GetProperty("active").GetProperty("asr").GetString(),
            "引导预读不得改盘");
    }

    [TestMethod]
    public void Reload_ShouldRaiseChanged()
    {
        var settings = Create();
        AppOptions? received = null;
        settings.Changed += (_, o) => received = o;

        settings.Reload();

        Assert.IsNotNull(received);
    }

    /// <summary>线上卷的首启种子：供应商转写 + 线上整理，且关掉本地回落。</summary>
    private static AppOptions OnlineSeed() => new()
    {
        Asr = new AsrOptions { Engine = AsrEngineKind.Provider, AllowLocalFallback = false },
        Polish = new PolishOptions { Engine = PolishEngineKind.Online },
        Provider = new ProviderOptions().WithActive(ProviderSlot.Asr, "qianwen-asr"),
    };

    private JsonAppSettings CreateWithSeed(AppOptions seed) =>
        new(ConfigPath, [new V1ToV2ConfigMigrator()], NullLogger<JsonAppSettings>.Instance, firstRunDefaults: seed);

    [TestMethod]
    public void Ctor_MissingFile_WithOnlineSeed_ShouldWriteOnlineDefaults()
    {
        // 线上卷不带 runtimes/：首启就不能是进程内推理，否则第一次按住说话就报模型加载失败。
        var settings = CreateWithSeed(OnlineSeed());

        Assert.AreEqual(AsrEngineKind.Provider, settings.Current.Asr.Engine);
        Assert.AreEqual(PolishEngineKind.Online, settings.Current.Polish.Engine);
        Assert.IsFalse(settings.Current.Asr.AllowLocalFallback, "只有线上用户的包不能为兜底白占显存");
        Assert.AreEqual("qianwen-asr", settings.Current.Provider.ActiveFor(ProviderSlot.Asr));

        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        Assert.AreEqual("Provider", document.RootElement.GetProperty("asr").GetProperty("engine").GetString());
    }

    [TestMethod]
    public void Ctor_ExistingConfig_ShouldIgnoreSeed()
    {
        // 用户已经改过配置：换卷、重装、升级都不能把它按种子覆盖回默认值。
        File.WriteAllText(
            ConfigPath,
            "{\"schemaVersion\":2,\"asr\":{\"engine\":\"InProcess\"},\"polish\":{\"engine\":\"Local\"}}");

        var settings = CreateWithSeed(OnlineSeed());

        Assert.AreEqual(AsrEngineKind.InProcess, settings.Current.Asr.Engine);
        Assert.AreEqual(PolishEngineKind.Local, settings.Current.Polish.Engine);
    }

    [TestMethod]
    public void Ctor_MissingKey_WithOnlineSeed_ShouldFillFromSeed()
    {
        // 旧配置缺 polish 整段：补齐时应该跟种子（线上），而不是回到硬编码的 Local。
        File.WriteAllText(
            ConfigPath,
            "{\"schemaVersion\":2,\"asr\":{\"engine\":\"Provider\"},\"provider\":{\"active\":{\"asr\":\"qianwen-asr\"}}}");

        var settings = CreateWithSeed(OnlineSeed());

        Assert.AreEqual(PolishEngineKind.Online, settings.Current.Polish.Engine);
        Assert.IsFalse(settings.Current.Asr.AllowLocalFallback, "缺失键也应该按种子补成关闭");
    }

    /// <summary>
    /// 旧 v2 配置无 <c>assistant</c> 节（09-配置与槽位契约 §2.4、§5.2、§7.2、§9「缺键补默认」）：
    /// <c>Load()</c> 必须补成默认值、保留其他用户值、回写一次，且二次加载不再写盘。
    /// </summary>
    [TestMethod]
    public void Load_LegacyConfigWithoutAssistant_ShouldFillDefaultsAndWriteBackOnce()
    {
        File.WriteAllText(ConfigPath, """{ "schemaVersion": 2, "autostart": true, "hotwords": { "biasMaxTerms": 7 } }""");
        var originalWriteTime = new FileInfo(ConfigPath).LastWriteTimeUtc;

        var settings = Create();

        // ① 其他键值不变。
        Assert.IsTrue(settings.Current.Autostart, "用户值 autostart 应保留");
        Assert.AreEqual(7, settings.Current.Hotwords.BiasMaxTerms, "用户值 hotwords.biasMaxTerms 应保留");

        // ② Assistant 为默认。
        Assert.IsNotNull(settings.Current.Assistant, "补缺后 Assistant 不得为 null");
        Assert.IsFalse(settings.Current.Assistant.Enabled);
        Assert.AreEqual(6000, settings.Current.Assistant.HangUpTimeoutMs);
        Assert.IsTrue(settings.Current.Assistant.AllowDictationFallback);

        // ③ 文件被回写且含 assistant 节（三个键齐全）。
        var json = File.ReadAllText(ConfigPath);
        StringAssert.Contains(json, "\"assistant\"");
        StringAssert.Contains(json, "\"hangUpTimeoutMs\": 6000");
        Assert.IsTrue(new FileInfo(ConfigPath).LastWriteTimeUtc >= originalWriteTime, "首次加载应回写");

        // ④ 再 Load() 一次不再回写。
        var afterFirst = File.ReadAllText(ConfigPath);
        var writtenAt = new FileInfo(ConfigPath).LastWriteTimeUtc;
        Thread.Sleep(1100); // 文件系统时间戳粒度可能为秒级，拉开间隔保证可区分
        Create();

        Assert.AreEqual(afterFirst, File.ReadAllText(ConfigPath), "二次加载不应改写内容");
        Assert.AreEqual(writtenAt, new FileInfo(ConfigPath).LastWriteTimeUtc, "二次加载不应再次写盘");
    }

    /// <summary>
    /// 只给了 <c>assistant.enabled</c> 时，其余两键按默认补齐；用户给的 <c>enabled=true</c> 保留（契约 §2.4）。
    /// </summary>
    [TestMethod]
    public void Load_PartialAssistant_ShouldFillMissingKeysAndKeepUserValue()
    {
        File.WriteAllText(ConfigPath, """{ "schemaVersion": 2, "assistant": { "enabled": true } }""");

        var settings = Create();

        Assert.IsNotNull(settings.Current.Assistant);
        Assert.IsTrue(settings.Current.Assistant.Enabled, "用户值 enabled=true 应保留");
        Assert.AreEqual(6000, settings.Current.Assistant.HangUpTimeoutMs, "缺键应补 6000");
        Assert.IsTrue(settings.Current.Assistant.AllowDictationFallback, "缺键应补 true");
    }

    /// <summary>
    /// 用户显式关掉 <c>allowDictationFallback</c>、改了 <c>hangUpTimeoutMs</c>：不得被默认值覆盖（契约 §2.2、§2.4）。
    /// </summary>
    [TestMethod]
    public void Load_UserCustomizedAssistant_ShouldNotBeOverriddenByDefaults()
    {
        File.WriteAllText(ConfigPath, """{ "schemaVersion": 2, "assistant": { "hangUpTimeoutMs": 12000, "allowDictationFallback": false } }""");

        var settings = Create();

        Assert.AreEqual(12000, settings.Current.Assistant.HangUpTimeoutMs);
        Assert.IsFalse(settings.Current.Assistant.AllowDictationFallback);
        Assert.IsFalse(settings.Current.Assistant.Enabled, "未给的键仍取默认 false");
    }
}
