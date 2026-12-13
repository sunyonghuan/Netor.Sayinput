using System.Text.Json;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 配置模型序列化测试：验证源生成上下文（AppOptionsJsonContext）覆盖
/// 07 §2.2 全量键，键名 camelCase、枚举为字符串、round-trip 保持值。
///
/// 注意：System.Text.Json 源生成器反序列化时，缺失键对应的 init 属性
/// 会得到 default(T)，不保留初始化器默认值（与反射 API 不同）。
/// 「补齐缺失项」因此必须由配置服务显式完成（07 §2.3），不在本模型层。
/// </summary>
[TestClass]
public sealed class AppOptionsSerializationTests
{
    [TestMethod]
    public void DefaultInstance_ShouldMatchContractDefaults()
    {
        var options = new AppOptions();

        Assert.AreEqual(2, options.SchemaVersion);
        Assert.IsTrue(options.TtsEnabled);
        Assert.AreEqual(InputMode.PushToTalk, options.InputMode);

        Assert.IsNotNull(options.Ptt);
        CollectionAssert.AreEqual(new[] { "left windows", "left alt" }, options.Ptt.Keys.ToArray());
        Assert.IsTrue(options.Ptt.KeepModel);

        Assert.IsNotNull(options.Wake);
        CollectionAssert.AreEqual(new[] { "小月" }, options.Wake.Words.ToArray());

        Assert.IsNotNull(options.Asr);
        Assert.AreEqual(AsrEngineKind.InProcess, options.Asr.Engine);
        Assert.AreEqual(ComputeBackend.Auto, options.Asr.Backend);
        Assert.AreEqual("models/Qwen3-ASR-1.7B-GGUF/Qwen3-ASR-1.7B-IQ4_NL.gguf", options.Asr.ModelPath);

        Assert.IsNotNull(options.Commands);
        CollectionAssert.AreEqual(new[] { "发送", "提交" }, options.Commands.Send.ToArray());

        Assert.IsNotNull(options.Ui);
        CollectionAssert.AreEqual(new[] { 34, 139, 34 }, options.Ui.PanelTextRgb.ToArray());
        Assert.IsTrue(options.Output.RestoreClipboardAfterSuccessfulInjection);
    }

    [TestMethod]
    public void Serialize_ShouldUseCamelCaseAndStringEnums()
    {
        var options = new AppOptions();

        var json = JsonSerializer.Serialize(options, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(json);
        StringAssert.Contains(json, "\"schemaVersion\"");
        StringAssert.Contains(json, "\"ttsEnabled\"");
        StringAssert.Contains(json, "\"inputMode\": \"PushToTalk\"");
        StringAssert.Contains(json, "\"backend\": \"Auto\"");
        StringAssert.Contains(json, "\"engine\": \"InProcess\"");
    }

    [TestMethod]
    public void RoundTrip_ShouldPreserveNestedValues()
    {
        var original = new AppOptions
        {
            SchemaVersion = 2,
            InputMode = InputMode.VoiceWake,
            Ptt = new PttOptions { Keys = ["left ctrl"], AutoEnter = false },
            Asr = new AsrOptions { Backend = ComputeBackend.Cuda, GpuLayers = 50 },
            Ui = new UiOptions { PanelTint = "FF0000FF", PanelMaxHeight = 320 },
        };

        var json = JsonSerializer.Serialize(original, AppOptionsJsonContext.Default.AppOptions);
        var restored = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(restored);
        Assert.AreEqual(InputMode.VoiceWake, restored.InputMode);
        Assert.IsNotNull(restored.Ptt);
        Assert.IsFalse(restored.Ptt.AutoEnter);
        CollectionAssert.AreEqual(new[] { "left ctrl" }, restored.Ptt.Keys.ToArray());
        Assert.IsNotNull(restored.Asr);
        Assert.AreEqual(ComputeBackend.Cuda, restored.Asr.Backend);
        Assert.AreEqual(50, restored.Asr.GpuLayers);
        Assert.IsNotNull(restored.Ui);
        Assert.AreEqual("FF0000FF", restored.Ui.PanelTint);
        Assert.AreEqual(320, restored.Ui.PanelMaxHeight);
    }

    [TestMethod]
    public void Deserialize_FullDefaultJson_ShouldCoverAllTopLevelKeys()
    {
        var json = """
        {
          "schemaVersion": 2,
          "autostart": false,
          "ttsEnabled": true,
          "inputMode": "PushToTalk",
          "ptt": { "keys": ["left windows", "left alt"], "keepModel": true },
                "wake": { "words": ["小月"], "threshold": 0.12 },
          "audio": { "sampleRate": 16000, "vadThreshold": 0.25 },
          "asr": { "engine": "InProcess", "backend": "Auto", "gpuLayers": 99 },
          "polish": { "enabled": true, "mode": "Light" },
          "output": { "paste": true, "restoreClipboardAfterSuccessfulInjection": true },
          "hotwords": { "staticFile": "terms.txt", "screenEnabled": true },
          "commands": { "send": ["发送", "提交"], "quit": ["退出", "关闭程序"] },
          "reminder": { "idleSeconds": 60 },
          "ui": { "overlayEnabled": true, "panelMaxHeight": 240 },
          "paths": { "remindersFile": "reminders.json", "logDir": "logs" }
        }
        """;

        var options = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(options);
        Assert.AreEqual(2, options.SchemaVersion);
        Assert.IsTrue(options.TtsEnabled);
        Assert.IsNotNull(options.Ptt);
        CollectionAssert.AreEqual(new[] { "left windows", "left alt" }, options.Ptt.Keys.ToArray());
        Assert.IsNotNull(options.Wake);
        Assert.AreEqual(0.12, options.Wake.Threshold);
        Assert.IsNotNull(options.Audio);
        Assert.AreEqual(16000, options.Audio.SampleRate);
        Assert.IsNotNull(options.Asr);
        Assert.AreEqual(AsrEngineKind.InProcess, options.Asr.Engine);
        Assert.IsNotNull(options.Commands);
        CollectionAssert.AreEqual(new[] { "发送", "提交" }, options.Commands.Send.ToArray());
        Assert.IsNotNull(options.Ui);
        Assert.AreEqual(240, options.Ui.PanelMaxHeight);
        Assert.IsNotNull(options.Paths);
        Assert.AreEqual("logs", options.Paths.LogDir);
        Assert.IsNotNull(options.Output);
        Assert.IsTrue(options.Output.RestoreClipboardAfterSuccessfulInjection);
    }

    [TestMethod]
    public void Deserialize_LegacyRestoreClipboardKey_ShouldNotEnableNewSetting()
    {
        var json = """{ "schemaVersion": 2, "output": { "restoreClipboard": true } }""";

        var options = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(options);
        Assert.IsNotNull(options.Output);
        Assert.IsFalse(options.Output.RestoreClipboardAfterSuccessfulInjection);
    }

    [TestMethod]
    public void Deserialize_MissingKeys_ShouldNotPreservePropertyInitializers()
    {
        // 锁定源生成器的真实行为：缺键时 init 属性为 default(T)，
        // 不保留初始化器默认值。补齐缺失项由配置服务负责（07 §2.3）。
        var json = """{ "schemaVersion": 2 }""";

        var options = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);
        Assert.IsNotNull(options);
        Assert.AreEqual(2, options.SchemaVersion);
        Assert.IsFalse(options.TtsEnabled);
        Assert.AreEqual(InputMode.PushToTalk, options.InputMode);
        Assert.IsNull(options.Asr);
        Assert.IsNull(options.Commands);
        Assert.IsNull(options.Commands);
    }

    [TestMethod]
    public void RoundTrip_CustomToAssistantWords_ShouldBePreserved()
    {
        // 锁定源生成上下文（AppOptionsJsonContext）对 commands 新增键 toAssistant 的往返能力：
        // 用户自定义的进入助理模式命令词，不得因序列化 / 反序列化丢失或串位。
        var original = new AppOptions
        {
            Commands = new CommandOptions { ToAssistant = ["助手模式", "进助手"] },
        };

        var json = JsonSerializer.Serialize(original, AppOptionsJsonContext.Default.AppOptions);
        var restored = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions);

        Assert.IsNotNull(restored);
        Assert.IsNotNull(restored.Commands);
        CollectionAssert.AreEqual(new[] { "助手模式", "进助手" }, restored.Commands.ToAssistant.ToArray());
    }
}
