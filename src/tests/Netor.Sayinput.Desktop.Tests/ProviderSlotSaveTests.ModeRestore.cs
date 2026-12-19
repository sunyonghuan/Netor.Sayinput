using System.ComponentModel;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>S6-SR / P01、P02：由设置页父模型按工作模式恢复供应商，保存只影响目标槽。</summary>
public sealed partial class ProviderSlotSaveTests
{
    private const int DictationMode = 0;
    private const int AssistantMode = 1;
    private const string OtherAsrId = "dicta-next";

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Reopen_BothSlotsSaved_RestoresSelectionForSavedModeAsync(bool assistantEnabled)
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled);
        AssertStoredSlots(settings.Reload(), assistantEnabled, AsrId, RealtimeId);

        var (page, _) = CreateViewModel(settings);

        AssertModeSelection(page, assistantEnabled);
        Assert.AreEqual(AsrEngineKind.Provider, page.Draft.AsrEngine);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SwitchMode_BothDraftSetters_RestoresWithoutChangingEngineOrSavingAsync(bool startInAssistant)
    {
        var settings = await CreateSlotSettingsAsync(startInAssistant);
        var store = new SlotFieldStore();
        int changes = 0;
        settings.Changed += (_, _) => Interlocked.Increment(ref changes);
        var (page, providers) = OpenWithFields(settings, store);
        AssertModeSelection(page, startInAssistant);
        await ReadRowAsync(providers, startInAssistant ? "voiceId" : "model");

        // 只改草稿。保存进程内引擎会触发配置自愈，清掉用于验证被动恢复的 ASR 选择。
        page.Draft.AsrEngine = AsrEngineKind.InProcess;
        page.Draft.WorkModeIndex = startInAssistant ? DictationMode : AssistantMode;

        AssertModeSelection(page, !startInAssistant);
        await ReadRowAsync(providers, startInAssistant ? "model" : "voiceId");
        Assert.AreEqual(AsrEngineKind.InProcess, page.Draft.AsrEngine, "WorkModeIndex overwrote the draft engine.");

        page.Draft.AssistantEnabled = startInAssistant;

        AssertModeSelection(page, startInAssistant);
        await ReadRowAsync(providers, startInAssistant ? "voiceId" : "model");
        Assert.AreEqual(AsrEngineKind.InProcess, page.Draft.AsrEngine, "AssistantEnabled overwrote the draft engine.");
        Assert.AreEqual(0, changes, "Passive mode changes must not publish saved settings.");
        Assert.AreEqual(0, store.Writes.Count, "Passive mode changes must not save provider parameters.");
        AssertStoredSlots(settings.Reload(), startInAssistant, AsrId, RealtimeId);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(GoneProviderId)]
    public async Task EnterAssistant_EmptyOrRemovedRealtime_ClearsFormAndPreservesSavedIdAsync(string realtimeId)
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled: false, realtimeId: realtimeId);
        var store = new SlotFieldStore();
        var (page, providers) = OpenWithFields(settings, store);
        AssertModeSelection(page, assistantEnabled: false);
        Assert.AreEqual("model-a", (await ReadRowAsync(providers, "model")).Text);

        page.Draft.WorkModeIndex = AssistantMode;

        AssertNoRealtimeSelection(providers, realtimeId);
        Assert.AreEqual(realtimeId, settings.Current.Provider.ActiveFor(ProviderSlot.Realtime));
        await page.SaveCommand.ExecuteAsync(null);
        Assert.IsFalse(page.SaveFailed, page.SaveErrorMessage);
        AssertStoredSlots(settings.Reload(), true, AsrId, realtimeId);
        var (reopened, restored) = OpenWithFields(settings, store);
        Assert.IsTrue(reopened.Draft.AssistantEnabled);
        AssertNoRealtimeSelection(restored, realtimeId);
        Assert.AreEqual(0, store.Writes.Count, "An empty form must not save another provider's parameters.");
    }

    [TestMethod]
    public async Task Refresh_SelectedRealtimeRemoved_DropsLoadedVoiceButKeepsSavedIdAsync()
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled: true);
        var store = new SlotFieldStore();
        var registry = new SlotFieldRegistry();
        var (page, providers) = OpenWithFields(settings, store, registry);
        AssertModeSelection(page, true);
        Assert.AreEqual("voice-a", (await ReadRowAsync(providers, "voiceId")).Text);

        registry.RemoveRealtime();
        providers.Refresh();

        AssertNoRealtimeSelection(providers, RealtimeId);
        AssertStoredSlots(settings.Current, true, AsrId, RealtimeId);
        Assert.AreEqual(0, store.Writes.Count, "Rescanning must not save the removed provider's form.");
    }

    [TestMethod]
    public async Task Save_ChangedAsrProvider_ReopensWithNewAsrAndOriginalVoiceAsync()
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled: false);
        var store = new SlotFieldStore();
        var (page, providers) = OpenWithFields(settings, store);
        AssertModeSelection(page, false);
        Assert.AreEqual("model-a", (await ReadRowAsync(providers, "model")).Text);

        providers.Selected = providers.Providers.Single(p => string.Equals(p.Id, OtherAsrId, StringComparison.Ordinal));
        Assert.AreEqual("model-b", (await ReadRowAsync(providers, "model")).Text);
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(page.SaveFailed, page.SaveErrorMessage);
        Assert.IsFalse(store.Writes.Contains(RealtimeId), "Changing ASR must not write realtime parameters.");
        AssertStoredSlots(settings.Reload(), false, OtherAsrId, RealtimeId);
        var (reopened, restored) = OpenWithFields(settings, store);
        AssertModeSelection(reopened, false, OtherAsrId);
        Assert.AreEqual("model-b", (await ReadRowAsync(restored, "model")).Text);
        reopened.Draft.AssistantEnabled = true;
        AssertModeSelection(reopened, true);
        Assert.AreEqual("voice-a", (await ReadRowAsync(restored, "voiceId")).Text);
    }

    [TestMethod]
    public async Task Save_ChangedRealtimeVoice_ReopensWithNewVoiceAndOriginalAsrAsync()
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled: true);
        var store = new SlotFieldStore();
        var (page, providers) = OpenWithFields(settings, store);
        AssertModeSelection(page, true);
        var voice = await ReadRowAsync(providers, "voiceId");
        Assert.AreEqual("voice-a", voice.Text);

        voice.Text = "voice-b";
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(page.SaveFailed, page.SaveErrorMessage);
        Assert.IsFalse(store.Writes.Contains(AsrId), "Changing realtime voice must not write ASR parameters.");
        AssertStoredSlots(settings.Reload(), true, AsrId, RealtimeId);
        var (reopened, restored) = OpenWithFields(settings, store);
        AssertModeSelection(reopened, true);
        Assert.AreEqual("voice-b", (await ReadRowAsync(restored, "voiceId")).Text);
        reopened.Draft.WorkModeIndex = DictationMode;
        AssertModeSelection(reopened, false);
        Assert.AreEqual("model-a", (await ReadRowAsync(restored, "model")).Text);
    }

    private async Task<IAppSettings> CreateSlotSettingsAsync(bool assistantEnabled, string realtimeId = RealtimeId)
    {
        var settings = CreateSettings(assistantEnabled: assistantEnabled);
        var initial = settings.Current;
        await SeedAsync(settings, initial with
        {
            Asr = initial.Asr with { Engine = AsrEngineKind.Provider },
            Provider = initial.Provider.WithActive(ProviderSlot.Asr, AsrId).WithActive(ProviderSlot.Realtime, realtimeId),
        });
        return settings;
    }

    private static void AssertStoredSlots(AppOptions saved, bool assistantEnabled, string asrId, string realtimeId)
    {
        Assert.AreEqual(assistantEnabled, saved.Assistant.Enabled);
        Assert.AreEqual(AsrEngineKind.Provider, saved.Asr.Engine);
        Assert.AreEqual(asrId, saved.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(realtimeId, saved.Provider.ActiveFor(ProviderSlot.Realtime));
    }

    private static void AssertModeSelection(SettingsViewModel page, bool assistantEnabled, string asrId = AsrId)
    {
        var providers = page.ProviderSettings;
        Assert.IsNotNull(providers);
        Assert.AreEqual(assistantEnabled, page.Draft.AssistantEnabled);
        Assert.AreEqual(assistantEnabled ? AssistantMode : DictationMode, page.Draft.WorkModeIndex);
        Assert.AreEqual(assistantEnabled ? RealtimeId : asrId, providers.Selected?.Id, "Wrong provider for draft mode.");
        Assert.AreEqual(assistantEnabled ? ProviderSlot.Realtime : ProviderSlot.Asr, providers.SelectedSlot);
        Assert.AreEqual(assistantEnabled ? "provider.active.realtime" : "provider.active.asr", providers.ActiveKeyText);
    }

    private static void AssertNoRealtimeSelection(ProviderSettingsViewModel providers, string realtimeId)
    {
        Assert.IsNull(providers.Selected, "Missing realtime must not select ASR or another available provider.");
        Assert.AreEqual(ProviderSlot.Unknown, providers.SelectedSlot);
        Assert.AreEqual("provider.active.realtime", providers.ActiveKeyText, "The empty assistant form must not show the ASR key.");
        Assert.IsFalse(providers.Loading);
        Assert.AreEqual(0, providers.Groups.Count, "The previous provider's groups must be cleared.");
        Assert.IsFalse(providers.HasSelection);
        Assert.IsFalse(providers.CanEdit);
        Assert.IsFalse(providers.HasFields, "The previous provider form is still visible.");
        if (realtimeId.Length > 0)
        {
            Assert.IsTrue(providers.StatusFailed);
            Assert.AreEqual(ProviderSettingsText.SelectionMissingNeutral, providers.StatusText);
        }
    }

    private static (SettingsViewModel Page, ProviderSettingsViewModel Providers) OpenWithFields(
        IAppSettings settings, SlotFieldStore store, SlotFieldRegistry? registry = null)
    {
        var providers = new ProviderSettingsViewModel(
            registry ?? new SlotFieldRegistry(), store, new FakeCli(), new FakeStream(), settings);
        var page = new SettingsViewModel(settings, new NoopSource(), new NoopHotkey(), new NoopAutostart(),
            new NoopProbe(), settings.Current.Asr, host: null, new NoopTerms(), providers: providers, models: null);
        return (page, providers);
    }

    // 先订阅再检查，兼容同步完成和后台返回。超时只用于在通知丢失时终止用例。
    private static async Task<ProviderFieldRow> ReadRowAsync(ProviderSettingsViewModel providers, string key)
    {
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoadingChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(ProviderSettingsViewModel.Loading) && !providers.Loading)
            {
                loaded.TrySetResult();
            }
        }

        providers.PropertyChanged += OnLoadingChanged;
        try
        {
            if (providers.Loading)
            {
                await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
        finally
        {
            providers.PropertyChanged -= OnLoadingChanged;
        }

        var row = providers.Groups.Single().Rows.Single();
        Assert.AreEqual(key, row.Key, "Wrong field after restoring the provider.");
        return row;
    }

    // 原 FakeRegistry 的字段为空；给两个槽不同的字段，才能检出残留表单和跨槽写入。
    private sealed class SlotFieldRegistry : IProviderRegistry
    {
        public IReadOnlyList<RegisteredProvider> Providers { get; private set; } =
        [
            WithField(AsrId, ProviderSlot.Asr, "model"),
            WithField(OtherAsrId, ProviderSlot.Asr, "model"),
            WithField(RealtimeId, ProviderSlot.Realtime, "voiceId"),
        ];

        public void RemoveRealtime() =>
            Providers = Providers.Where(p => p.Descriptor.Slot != ProviderSlot.Realtime).ToArray();

        public IReadOnlyList<RegisteredProvider> Scan() => Providers;
        public ProviderDescriptor? Active(ProviderSlot slot) => null;
        public void SetActive(ProviderSlot slot, string? providerId) { }

        private static RegisteredProvider WithField(string id, ProviderSlot slot, string key) => new()
        {
            Descriptor = Descriptor(id, slot) with
            {
                Fields = [new ProviderField { Key = key, Label = key, Type = ProviderFieldType.String }],
            },
            Availability = ProviderAvailability.Available,
        };
    }

    private sealed class SlotFieldStore : IProviderConfigStore
    {
        private readonly Dictionary<string, IReadOnlyDictionary<string, object?>> _values = new(StringComparer.Ordinal)
        {
            [AsrId] = new Dictionary<string, object?> { ["model"] = "model-a" },
            [OtherAsrId] = new Dictionary<string, object?> { ["model"] = "model-b" },
            [RealtimeId] = new Dictionary<string, object?> { ["voiceId"] = "voice-a" },
        };

        public List<string> Writes { get; } = [];

        public ProviderConfigSnapshot Read(ProviderDescriptor provider) =>
            new() { Values = _values[provider.Id], Existed = true };

        public bool TryWrite(ProviderDescriptor provider, IReadOnlyDictionary<string, object?> values, out string? error)
        {
            Writes.Add(provider.Id);
            _values[provider.Id] = new Dictionary<string, object?>(values, StringComparer.Ordinal);
            error = null;
            return true;
        }

        public string GetConfigPath(ProviderDescriptor provider) => Path.Combine(provider.DirectoryPath, "config.json");
    }
}
