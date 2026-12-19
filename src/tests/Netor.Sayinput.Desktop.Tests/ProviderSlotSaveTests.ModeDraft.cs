using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>SR-T2 / P01、P02：跨模式保留未保存的选择与参数，由设置页底部一次提交。</summary>
public sealed partial class ProviderSlotSaveTests
{
    private const string DraftModel = "model-edited";
    private const string DraftVoice = "voice-edited";

    [TestMethod]
    [DataRow(RealtimeId, false)]
    [DataRow("", false)]
    [DataRow(RealtimeId, true)]
    public async Task Save_FirstAsrDraftSwitchedToAssistant_PersistsOnlyAsrAsync(string realtimeId, bool loadOtherForm)
    {
        var settings = await CreateEmptyAsrSettingsAsync(realtimeId);
        var store = new SlotFieldStore();
        int changes = 0;
        settings.Changed += (_, _) => Interlocked.Increment(ref changes);
        var (page, providers) = OpenWithFields(settings, store);
        await EditFirstAsrAsync(page, providers);

        page.Draft.WorkModeIndex = AssistantMode;
        // 前两组直接保存。另等一次完整回填，确保未改的表单即使已加载也不会被回写。
        if (loadOtherForm)
        {
            AssertModeSelection(page, true);
            Assert.AreEqual("voice-a", (await ReadRowAsync(providers, "voiceId")).Text);
        }

        AssertNoDraftWrites(changes, store);
        await page.SaveCommand.ExecuteAsync(null);

        AssertSavedOnce(page, changes, store, AsrId);
        await AssertReopenedInAssistantAsync(settings, store, realtimeId, "voice-a");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Save_VoiceDraftSwitchedToDictation_PersistsOnlyRealtimeAsync(bool loadOtherForm)
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled: true);
        var store = new SlotFieldStore();
        int changes = 0;
        settings.Changed += (_, _) => Interlocked.Increment(ref changes);
        var (page, providers) = OpenWithFields(settings, store);
        await EditVoiceAsync(page, providers);

        page.Draft.AssistantEnabled = false;
        if (loadOtherForm)
        {
            AssertModeSelection(page, false);
            Assert.AreEqual("model-a", (await ReadRowAsync(providers, "model")).Text);
        }

        AssertNoDraftWrites(changes, store);
        await page.SaveCommand.ExecuteAsync(null);

        AssertSavedOnce(page, changes, store, RealtimeId);
        AssertStoredSlots(settings.Reload(), false, AsrId, RealtimeId);
        var (reopened, restored) = OpenWithFields(settings, store);
        AssertModeSelection(reopened, false);
        Assert.AreEqual(AsrEngineKind.Provider, reopened.Draft.AsrEngine);
        Assert.AreEqual("model-a", (await ReadRowAsync(restored, "model")).Text);
        reopened.Draft.WorkModeIndex = AssistantMode;
        AssertModeSelection(reopened, true);
        Assert.AreEqual(DraftVoice, (await ReadRowAsync(restored, "voiceId")).Text);
    }

    [TestMethod]
    public async Task SwitchMode_UnsavedRoundTrip_RestoresBothDraftsWithoutWritingAsync()
    {
        var settings = await CreateEmptyAsrSettingsAsync(RealtimeId);
        var store = new SlotFieldStore();
        int changes = 0;
        settings.Changed += (_, _) => Interlocked.Increment(ref changes);
        var (page, providers) = OpenWithFields(settings, store);
        await EditFirstAsrAsync(page, providers);
        page.Draft.AssistantEnabled = true;
        await EditVoiceAsync(page, providers);

        page.Draft.WorkModeIndex = DictationMode;
        AssertModeSelection(page, false);
        Assert.AreEqual(AsrEngineKind.Provider, page.Draft.AsrEngine);
        Assert.AreEqual(DraftModel, (await ReadRowAsync(providers, "model")).Text);
        page.Draft.AssistantEnabled = true;
        AssertModeSelection(page, true);
        Assert.AreEqual(DraftVoice, (await ReadRowAsync(providers, "voiceId")).Text);

        AssertNoDraftWrites(changes, store);
        var saved = settings.Reload();
        Assert.IsFalse(saved.Assistant.Enabled);
        Assert.AreEqual(AsrEngineKind.InProcess, saved.Asr.Engine);
        Assert.AreEqual(string.Empty, saved.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(RealtimeId, saved.Provider.ActiveFor(ProviderSlot.Realtime));
    }

    [TestMethod]
    public async Task Save_BothSlotsInitiallyEmpty_PersistsBothSelectionsAndFieldsTogetherAsync()
    {
        var settings = CreateSettings(assistantEnabled: false);
        var store = new SlotFieldStore();
        int changes = 0;
        settings.Changed += (_, _) => Interlocked.Increment(ref changes);
        var (page, providers) = OpenWithFields(settings, store);
        await EditFirstAsrAsync(page, providers);
        page.Draft.WorkModeIndex = AssistantMode;
        AssertNoRealtimeSelection(providers, string.Empty);
        providers.Selected = providers.Providers.Single(p => string.Equals(p.Id, RealtimeId, StringComparison.Ordinal));
        await EditVoiceAsync(page, providers);
        AssertNoDraftWrites(changes, store);

        await page.SaveCommand.ExecuteAsync(null);

        AssertSavedOnce(page, changes, store, AsrId, RealtimeId);
        await AssertReopenedInAssistantAsync(settings, store, RealtimeId, DraftVoice);
    }

    private async Task<IAppSettings> CreateEmptyAsrSettingsAsync(string realtimeId)
    {
        var settings = CreateSettings(assistantEnabled: false);
        await SeedAsync(settings, settings.Current with
        {
            Provider = settings.Current.Provider.WithActive(ProviderSlot.Realtime, realtimeId),
        });
        Assert.AreEqual(realtimeId, settings.Current.Provider.ActiveFor(ProviderSlot.Realtime));
        return settings;
    }

    private static async Task EditFirstAsrAsync(SettingsViewModel page, ProviderSettingsViewModel providers)
    {
        Assert.IsFalse(page.Draft.AssistantEnabled);
        Assert.AreEqual(string.Empty, page.Current.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(AsrEngineKind.InProcess, page.Draft.AsrEngine);
        Assert.IsNull(providers.Selected, "Empty ASR must not borrow the saved realtime selection.");

        providers.Selected = providers.Providers.Single(p => string.Equals(p.Id, AsrId, StringComparison.Ordinal));
        AssertModeSelection(page, false);
        Assert.AreEqual(AsrEngineKind.Provider, page.Draft.AsrEngine);
        var model = await ReadRowAsync(providers, "model");
        Assert.AreEqual("model-a", model.Text);
        model.Text = DraftModel;
    }

    private static async Task EditVoiceAsync(SettingsViewModel page, ProviderSettingsViewModel providers)
    {
        AssertModeSelection(page, true);
        var voice = await ReadRowAsync(providers, "voiceId");
        Assert.AreEqual("voice-a", voice.Text);
        voice.Text = DraftVoice;
    }

    private static void AssertNoDraftWrites(int changes, SlotFieldStore store)
    {
        Assert.AreEqual(0, changes, "Editing or switching mode published settings before Save.");
        Assert.AreEqual(0, store.Writes.Count, "Editing or switching mode saved provider parameters.");
    }

    private static void AssertSavedOnce(SettingsViewModel page, int changes, SlotFieldStore store, params string[] ids)
    {
        Assert.IsFalse(page.SaveFailed, page.SaveErrorMessage);
        // Reload 也会发出 Changed，必须先核对本次保存的通知次数。
        Assert.AreEqual(1, changes, "One Save must publish both slots together.");
        CollectionAssert.AreEquivalent(ids, store.Writes, "Only edited providers should be written, once each.");
        Assert.IsFalse(store.Read(Descriptor(AsrId, ProviderSlot.Asr)).Values.ContainsKey("voiceId"));
        Assert.IsFalse(store.Read(Descriptor(RealtimeId, ProviderSlot.Realtime)).Values.ContainsKey("model"));
    }

    private static async Task AssertReopenedInAssistantAsync(
        IAppSettings settings, SlotFieldStore store, string realtimeId, string expectedVoice)
    {
        AssertStoredSlots(settings.Reload(), true, AsrId, realtimeId);
        var (reopened, restored) = OpenWithFields(settings, store);
        Assert.IsTrue(reopened.Draft.AssistantEnabled);
        Assert.AreEqual(AsrEngineKind.Provider, reopened.Draft.AsrEngine);
        if (realtimeId.Length == 0)
        {
            AssertNoRealtimeSelection(restored, realtimeId);
        }
        else
        {
            AssertModeSelection(reopened, true);
            Assert.AreEqual(expectedVoice, (await ReadRowAsync(restored, "voiceId")).Text);
        }

        reopened.Draft.WorkModeIndex = DictationMode;
        AssertModeSelection(reopened, false);
        Assert.AreEqual(AsrEngineKind.Provider, reopened.Draft.AsrEngine);
        Assert.AreEqual(DraftModel, (await ReadRowAsync(restored, "model")).Text);
    }
}
