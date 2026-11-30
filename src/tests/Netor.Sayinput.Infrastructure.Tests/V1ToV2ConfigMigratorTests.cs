using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class V1ToV2ConfigMigratorTests
{
    private static readonly V1ToV2ConfigMigrator Migrator = new();

    [TestMethod]
    public void FromVersion_ShouldBeOne_ToVersion_ShouldBeTwo()
    {
        Assert.AreEqual(1, Migrator.FromVersion);
        Assert.AreEqual(2, Migrator.ToVersion);
    }

    [TestMethod]
    public void Migrate_InputModeVoiceWake_ShouldMapToCamelCaseVoiceWake()
    {
        var source = new JsonObject { ["input_mode"] = "voice_wake" };

        var result = Migrator.Migrate(source, NullLogger.Instance);

        Assert.AreEqual("VoiceWake", result["inputMode"]!.GetValue<string>());
    }

    [TestMethod]
    public void Migrate_FlatPttKeys_ShouldNestUnderPtt()
    {
        var source = new JsonObject
        {
            ["ptt_keep_model"] = false,
            ["ptt_idle_unload_seconds"] = 15,
        };

        var result = Migrator.Migrate(source, NullLogger.Instance);

        var ptt = result["ptt"]!.AsObject();
        Assert.AreEqual(false, ptt["keepModel"]!.GetValue<bool>());
        Assert.AreEqual(15, ptt["idleUnloadSeconds"]!.GetValue<int>());
    }

    [TestMethod]
    public void Migrate_Device_ShouldResetBackendToAuto()
    {
        var source = new JsonObject { ["device"] = "cuda" };

        var result = Migrator.Migrate(source, NullLogger.Instance);

        Assert.AreEqual("Auto", result["asr"]!["backend"]!.GetValue<string>());
    }

    [TestMethod]
    public void Migrate_PolishModeChinese_ShouldMapToEnglishEnum()
    {
        var source = new JsonObject { ["polish_mode"] = "小范围整理" };

        var result = Migrator.Migrate(source, NullLogger.Instance);

        Assert.AreEqual("Light", result["polish"]!["mode"]!.GetValue<string>());
    }

    [TestMethod]
    public void Migrate_PolishModeDeep_ShouldMapToDeep()
    {
        var source = new JsonObject { ["polish_mode"] = "深度整理" };

        var result = Migrator.Migrate(source, NullLogger.Instance);

        Assert.AreEqual("Deep", result["polish"]!["mode"]!.GetValue<string>());
    }
    [TestMethod]
    public void Migrate_PolishModeGenZ_ShouldStillMapToGenZ()
    {
        var source = new JsonObject { ["polish_mode"] = "00后整理" };

        var result = Migrator.Migrate(source, NullLogger.Instance);

        Assert.AreEqual("GenZ", result["polish"]!["mode"]!.GetValue<string>());
    }

    [TestMethod]
    [DataRow("技术整理", "Tech")]
    [DataRow("软件工程师", "Tech")]
    [DataRow("tech", "Tech")]
    [DataRow("方案整理", "Spec")]
    [DataRow("技术方案", "Spec")]
    [DataRow("spec", "Spec")]
    [DataRow("评审整理", "Review")]
    [DataRow("代码评审", "Review")]
    [DataRow("review", "Review")]
    public void Migrate_NewPersonas_ShouldMapToEnglishEnum(string chinese, string expected)
    {
        var source = new JsonObject { ["polish_mode"] = chinese };

        var result = Migrator.Migrate(source, NullLogger.Instance);

        Assert.AreEqual(expected, result["polish"]!["mode"]!.GetValue<string>());
    }

    [TestMethod]
    public void Migrate_ModelPathAndPort_ShouldMoveUnderAsr()
    {
        var source = new JsonObject
        {
            ["gguf_model"] = "models/model.gguf",
            ["llama_port"] = 8901,
        };

        var result = Migrator.Migrate(source, NullLogger.Instance);

        Assert.AreEqual("models/model.gguf", result["asr"]!["modelPath"]!.GetValue<string>());
        Assert.AreEqual(8901, result["asr"]!["httpPort"]!.GetValue<int>());
    }

    [TestMethod]
    public void Migrate_PanelMaxHeight_ShouldMoveUnderUi()
    {
        var source = new JsonObject { ["panel_max_h"] = 300 };

        var result = Migrator.Migrate(source, NullLogger.Instance);

        Assert.AreEqual(300, result["ui"]!["panelMaxHeight"]!.GetValue<int>());
    }

    [TestMethod]
    public void Migrate_UnknownKeys_ShouldBePreservedInLegacy()
    {
        var source = new JsonObject
        {
            ["some_custom_key"] = "value",
            ["nested"] = new JsonObject { ["x"] = 1 },
        };

        var result = Migrator.Migrate(source, NullLogger.Instance);

        var legacy = result["legacy"]!.AsObject();
        Assert.AreEqual("value", legacy["some_custom_key"]!.GetValue<string>());
        Assert.AreEqual(1, legacy["nested"]!["x"]!.GetValue<int>());
    }

    [TestMethod]
    public void Migrate_ShouldSetSchemaVersionToTwo()
    {
        var result = Migrator.Migrate(new JsonObject(), NullLogger.Instance);

        Assert.AreEqual(2, result["schemaVersion"]!.GetValue<int>());
    }
}
