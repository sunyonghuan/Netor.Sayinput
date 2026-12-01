using System.Text.Json;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>整理方式与线上参数的草稿往返、超时钳制与保存前校验（04 线上整理方案 S5、§6.3）。</summary>
[TestClass]
public sealed class SettingsDraftOnlineTests
{
    [TestMethod]
    public void DefaultDraft_IsLocalAndHidesOnlineFields()
    {
        var draft = SettingsDraft.From(new AppOptions());
        Assert.AreEqual(PolishEngineKind.Local, draft.PolishEngine);
        Assert.IsTrue(draft.IsLocalPolish);
        Assert.IsFalse(draft.IsOnlinePolish);
    }

    [TestMethod]
    public void SwitchingEngine_NotifiesVisibility()
    {
        var draft = SettingsDraft.From(new AppOptions());
        var notified = new List<string?>();
        draft.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        draft.PolishEngine = PolishEngineKind.Online;

        Assert.IsTrue(notified.Contains(nameof(SettingsDraft.IsOnlinePolish)));
        Assert.IsTrue(notified.Contains(nameof(SettingsDraft.IsLocalPolish)));
        Assert.IsTrue(draft.IsOnlinePolish);
    }

    [TestMethod]
    public void OnlineFields_RoundTripThroughConfiguration()
    {
        var options = new AppOptions
        {
            Polish = new PolishOptions
            {
                Engine = PolishEngineKind.Online,
                OnlineBaseUrl = "https://api.openai.com/v1",
                OnlineApiKey = "sk-test",
                OnlineModel = "gpt-4o",
                OnlineTimeoutSeconds = 90,
            },
        };

        var draft = SettingsDraft.From(options);
        Assert.AreEqual("https://api.openai.com/v1", draft.OnlineBaseUrl);
        Assert.AreEqual("sk-test", draft.OnlineApiKey);
        Assert.AreEqual("gpt-4o", draft.OnlineModel);
        Assert.AreEqual(90, draft.OnlineTimeoutSeconds);

        var json = JsonSerializer.Serialize(draft.ToOptions(options), AppOptionsJsonContext.Default.AppOptions);
        var restored = SettingsDraft.From(JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions)!);
        Assert.AreEqual(PolishEngineKind.Online, restored.PolishEngine);
        Assert.AreEqual("https://api.openai.com/v1", restored.OnlineBaseUrl);
        Assert.AreEqual("sk-test", restored.OnlineApiKey);
        Assert.AreEqual("gpt-4o", restored.OnlineModel);
        Assert.AreEqual(90, restored.OnlineTimeoutSeconds);
    }

    [TestMethod]
    public void Timeout_IsClampedOnSave()
    {
        var options = new AppOptions();
        var draft = SettingsDraft.From(options);

        draft.OnlineTimeoutSeconds = 1;
        Assert.AreEqual(10, draft.ToOptions(options).Polish.OnlineTimeoutSeconds);

        draft.OnlineTimeoutSeconds = 100_000;
        Assert.AreEqual(600, draft.ToOptions(options).Polish.OnlineTimeoutSeconds);
    }

    [TestMethod]
    public void EmptyModel_FallsBackToDefaultOnSave()
    {
        var options = new AppOptions();
        var draft = SettingsDraft.From(options);
        draft.OnlineModel = "   ";
        Assert.AreEqual("gpt-4o-mini", draft.ToOptions(options).Polish.OnlineModel);
    }

    [TestMethod]
    public void LocalEngine_SkipsOnlineValidation()
    {
        var polish = new PolishOptions { Engine = PolishEngineKind.Local };
        Assert.IsNull(SettingsViewModel.ValidateOnline(polish));
    }

    [TestMethod]
    public void OnlineEngine_RequiresBaseUrlAndKey()
    {
        Assert.AreEqual(
            SettingLabels.OnlineBaseUrlRequired,
            SettingsViewModel.ValidateOnline(new PolishOptions { Engine = PolishEngineKind.Online }));

        Assert.AreEqual(
            SettingLabels.OnlineBaseUrlRequired,
            SettingsViewModel.ValidateOnline(new PolishOptions
            {
                Engine = PolishEngineKind.Online,
                OnlineBaseUrl = "   ",
                OnlineApiKey = "sk-test",
            }));

        Assert.AreEqual(
            SettingLabels.OnlineBaseUrlInvalid,
            SettingsViewModel.ValidateOnline(new PolishOptions
            {
                Engine = PolishEngineKind.Online,
                OnlineBaseUrl = "api.openai.com/v1",
                OnlineApiKey = "sk-test",
            }));

        Assert.AreEqual(
            SettingLabels.OnlineApiKeyRequired,
            SettingsViewModel.ValidateOnline(new PolishOptions
            {
                Engine = PolishEngineKind.Online,
                OnlineBaseUrl = "https://api.openai.com/v1",
                OnlineApiKey = "",
            }));
    }

    [TestMethod]
    public void OnlineEngine_CompleteConfigPassesValidation()
    {
        Assert.IsNull(SettingsViewModel.ValidateOnline(new PolishOptions
        {
            Engine = PolishEngineKind.Online,
            OnlineBaseUrl = "https://api.openai.com/v1",
            OnlineApiKey = "sk-test",
        }));
    }
}
