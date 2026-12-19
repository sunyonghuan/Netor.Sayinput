using System.Text.Json;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// <c>fields[].choices</c> 的界面行为（05 §5.5）：下拉初始只有当前值，
/// 拉取后用命令返回的候选替换，且当前值尽量保留。
/// </summary>
[TestClass]
public sealed class ProviderFieldRowChoicesTests
{
    private static ProviderField ModelField(string? defaultModel = "moss-live-1.0") => new()
    {
        Key = "model",
        Label = "模型 ID",
        Type = ProviderFieldType.String,
        Default = defaultModel is null ? null : JsonSerializer.SerializeToElement(defaultModel),
        Constraints = new ProviderFieldConstraints { MaxLength = 64 },
        Choices = new ProviderFieldChoices { Command = "models" },
    };

    private static ProviderEnumOption Option(string value) => new() { Value = value, Label = value };

    private static ProviderFieldRow BuildVoiceRow(IReadOnlyDictionary<string, object?> values, string defaultVoice = "")
    {
        var field = ModelField(defaultVoice) with
        {
            Key = "voiceId",
            Label = "Voice",
            Required = true,
            Choices = new ProviderFieldChoices { Command = "voices" },
        };

        return ProviderFormBuilder.Build([field], values).Single().Rows.Single();
    }

    [TestMethod]
    public void Build_EmptyVoiceDefaultAndNoSavedValue_LeavesPickerEmpty()
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);

        var row = BuildVoiceRow(values);

        Assert.IsNull(row.Selected, "An unset voice must have no selection.");
        Assert.AreEqual(0, row.Options.Count, "An empty default must not create a blank option.");
        Assert.AreEqual(string.Empty, (string?)row.ReadValue(), "First use must not assign a voice ID.");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("voice-a")]
    public void Build_AfterSavingSecondVoice_RestoresOnlySavedIdBeforeFetch(string defaultVoice)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var row = BuildVoiceRow(values, defaultVoice);
        row.ApplyChoices([Option("voice-a"), new ProviderEnumOption { Value = "voice-b", Label = "Willow" }]);
        row.Selected = row.Options[1];
        values[row.Key] = row.ReadValue();

        var restored = BuildVoiceRow(values, defaultVoice);

        Assert.AreEqual("voice-b", (string?)values["voiceId"], "Save the second ID, not its label or the first ID.");
        Assert.AreEqual(1, restored.Options.Count, "Reopening must restore only the saved voice.");
        Assert.AreSame(restored.Options[0], restored.Selected, "The single option must be selected before fetching.");
        Assert.AreEqual("voice-b", restored.Selected?.Value, "The saved ID must take precedence over the default.");
        Assert.AreEqual("voice-b", ProviderSettingsText.OptionText(restored.Selected), "Show the ID until a name is fetched.");
        Assert.IsFalse(restored.IsEmptyChoice(), "A restored voice must not be skipped as empty.");
        Assert.IsTrue(restored.Validate(), restored.Error);
        Assert.AreEqual("voice-b", (string?)restored.ReadValue(), "Saving without fetching must preserve the ID.");
    }

    [TestMethod]
    public void ApplyChoices_SavedVoiceInResults_KeepsIdAndShowsNameAcrossEmptyRefresh()
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["voiceId"] = "voice-b" };
        var row = BuildVoiceRow(values, defaultVoice: "voice-a");
        var voice = new ProviderEnumOption { Value = "voice-b", Label = "Willow" };

        row.ApplyChoices([Option("voice-a"), voice]);

        Assert.AreEqual(2, row.Options.Count, "Manual refresh must replace the single restored option.");
        Assert.AreEqual(voice, row.Selected, "Keep the saved voice even when it is not first.");
        Assert.AreEqual(voice.Label, ProviderSettingsText.OptionText(row.Selected), "Show the fetched name.");
        Assert.AreEqual(voice.Value, (string?)row.ReadValue(), "The display name must not replace the saved ID.");

        row.ApplyChoices([]);

        Assert.AreEqual(2, row.Options.Count, "An empty refresh must keep the available voices.");
        Assert.AreEqual(voice, row.Selected, "An empty refresh must keep the selected ID and name.");
        Assert.AreEqual(voice.Value, (string?)row.ReadValue(), "An empty refresh must not erase the saved ID.");
    }

    [TestMethod]
    public void 声明choices的字段渲染为下拉而非文本框()
    {
        var row = new ProviderFieldRow(ModelField(), "moss-live-1.0");

        Assert.IsTrue(row.HasChoices);
        Assert.IsTrue(row.IsPicker);
        Assert.IsFalse(row.IsStringLike, "带 choices 的 string 不应再显示普通输入框");
    }

    [TestMethod]
    public void 未声明choices的字段仍是文本框()
    {
        var field = new ProviderField { Key = "endpoint", Label = "地址", Type = ProviderFieldType.String };
        var row = new ProviderFieldRow(field, "wss://example.com");

        Assert.IsFalse(row.HasChoices);
        Assert.IsFalse(row.IsPicker);
        Assert.IsTrue(row.IsStringLike);
    }

    [TestMethod]
    public void 初始候选只有默认值一项()
    {
        var row = new ProviderFieldRow(ModelField(), "moss-live-1.0");

        Assert.AreEqual(1, row.Options.Count);
        Assert.AreEqual("moss-live-1.0", row.Options[0].Value);
        Assert.AreEqual("moss-live-1.0", row.Selected?.Value);
    }

    [TestMethod]
    public void 拉取后替换候选并保留当前值()
    {
        var row = new ProviderFieldRow(ModelField(), "moss-live-1.0-2026-11-02");

        row.ApplyChoices([Option("moss-live-1.0"), Option("moss-live-1.0-2026-11-02")]);

        Assert.AreEqual(2, row.Options.Count);
        Assert.AreEqual("moss-live-1.0-2026-11-02", row.Selected?.Value, "当前值仍在新列表中应保留");
    }

    [TestMethod]
    public void 当前值不在新列表时回落到第一项()
    {
        var row = new ProviderFieldRow(ModelField(), "unknown-model");

        row.ApplyChoices([Option("a"), Option("b")]);

        Assert.AreEqual("a", row.Selected?.Value);
        Assert.AreEqual("a", (string?)row.ReadValue());
    }

    [TestMethod]
    public void 选中项写回配置值()
    {
        var row = new ProviderFieldRow(ModelField(), null);

        row.ApplyChoices([Option("a"), Option("b")]);
        row.Selected = row.Options[1];

        Assert.AreEqual("b", (string?)row.ReadValue());
        Assert.AreEqual("b", row.Text, "选中项应同步到文本，避免存盘读到旧值");
    }

    [TestMethod]
    public void 手填的值在拉取前也能存进配置()
    {
        var row = new ProviderFieldRow(ModelField(), null);
        row.Text = "hand-typed";
        row.Selected = null;

        Assert.AreEqual("hand-typed", (string?)row.ReadValue());
    }

    [TestMethod]
    public void 拉取命令未注入时按钮不可用()
    {
        var row = new ProviderFieldRow(ModelField(), null);

        Assert.IsFalse(row.HasFetchButton);
        Assert.IsNull(row.FetchChoicesCommand);
    }

    [TestMethod]
    public void 注入拉取命令后按钮可用()
    {
        var row = new ProviderFieldRow(ModelField(), null);
        var command = new Netor.Sayinput.Desktop.Mvvm.AsyncRelayCommand(() => Task.CompletedTask);

        row.AttachFetchCommand(command);

        Assert.IsTrue(row.HasFetchButton);
        Assert.AreSame(command, row.FetchChoicesCommand);
    }

    [TestMethod]
    public void 未声明label时拉取按钮用内置文案()
    {
        var row = new ProviderFieldRow(ModelField(), null);

        Assert.AreEqual(ProviderSettingsText.FetchChoices, row.ChoicesLabel);
    }

    [TestMethod]
    public void 声明label时用声明文案()
    {
        var field = ModelField() with
        {
            Choices = new ProviderFieldChoices { Command = "models", Label = "拉取可用模型" },
        };
        var row = new ProviderFieldRow(field, null);

        Assert.AreEqual("拉取可用模型", row.ChoicesLabel);
    }

    [TestMethod]
    public void 空候选集不清空当前值()
    {
        var row = new ProviderFieldRow(ModelField(), "moss-live-1.0");
        var before = (string?)row.ReadValue();
        var beforeCount = row.Options.Count;

        row.ApplyChoices([]);

        Assert.AreEqual(beforeCount, row.Options.Count, "空集时下拉内容不应被清空");
        Assert.AreEqual(before, (string?)row.ReadValue(), "命令返回空集时不应静默丢掉用户填的值");
        Assert.AreEqual("moss-live-1.0", row.Selected?.Value);
    }
}
