using System.ComponentModel;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>SR-T3-R3：同页连续保存时，区分仍可见的选择与用户已清空的选择。</summary>
public sealed partial class ProviderSlotSaveTests
{
    [TestMethod]
    public async Task Save_PersistedAsrWithoutReselection_EngineCycleKeepsBothSlotsAsync()
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled: false);
        var store = new SlotFieldStore();
        var page = await OpenPersistedAsrAsync(settings, store);

        // 仅切换引擎。初始化选中的 A 不是一次用户改选，也不先保存。
        await SaveInProcessAsync(page, settings, store);
        await SaveProviderAndReopenAsync(page, settings, store, AsrId, "model-a");
    }

    [TestMethod]
    public async Task Save_PersistedAsrChangedBeforeInProcess_RestoresLatestSelectionAsync()
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled: false);
        var store = new SlotFieldStore();
        var page = await OpenPersistedAsrAsync(settings, store);
        var providers = page.ProviderSettings;
        Assert.IsNotNull(providers);

        ChangeAsrSelection(providers, OtherAsrId);
        AssertModeSelection(page, false, OtherAsrId);
        Assert.AreEqual("model-b", (await ReadRowAsync(providers, "model")).Text);
        AssertStoredSlots(settings.Current, false, AsrId, RealtimeId);

        await SaveInProcessAsync(page, settings, store);
        await SaveProviderAndReopenAsync(page, settings, store, OtherAsrId, "model-b");
    }

    [TestMethod]
    public async Task Save_InitiallyEmptyAsr_FirstSelectionSurvivesEngineCycleAsync()
    {
        var settings = await CreateEmptyAsrSettingsAsync(RealtimeId);
        var store = new SlotFieldStore();
        var page = await SelectFirstAsrAsync(settings, store);

        await SaveInProcessAsync(page, settings, store);
        await SaveProviderAndReopenAsync(page, settings, store, AsrId, "model-a");
    }

    [TestMethod]
    public async Task Save_InitiallyEmptyAsr_WithoutSelectionStaysEmptyAfterEngineCycleAsync()
    {
        var settings = await CreateEmptyAsrSettingsAsync(RealtimeId);
        var store = new SlotFieldStore();
        var (page, providers) = OpenWithFields(settings, store);

        Assert.AreEqual(AsrEngineKind.InProcess, page.Draft.AsrEngine);
        Assert.IsNull(providers.Selected, "空 ASR 槽不得因实时供应商或数据绑定重建而推断出供应商。");
        AssertEmptyAsr(settings.Current, store);
        Assert.AreEqual(string.Empty, settings.Current.Provider.ActiveFor(ProviderSlot.Asr));

        await SaveEmptyInProcessAsync(page, settings, store);
        await SaveEmptyProviderAndReopenAsync(page, settings, store);
    }

    private static async Task<SettingsViewModel> OpenPersistedAsrAsync(IAppSettings settings, SlotFieldStore store)
    {
        AssertStoredSlots(settings.Reload(), false, AsrId, RealtimeId);
        var (page, providers) = OpenWithFields(settings, store);
        AssertModeSelection(page, assistantEnabled: false);
        Assert.AreEqual(AsrEngineKind.Provider, page.Draft.AsrEngine);
        Assert.AreEqual("model-a", (await ReadRowAsync(providers, "model")).Text);
        AssertCycleFields(store);
        return page;
    }

    private static async Task<SettingsViewModel> SelectFirstAsrAsync(IAppSettings settings, SlotFieldStore store)
    {
        AssertEmptyAsr(settings.Reload(), store);
        var (page, providers) = OpenWithFields(settings, store);
        Assert.AreEqual(AsrEngineKind.InProcess, page.Draft.AsrEngine);
        Assert.IsNull(providers.Selected, "空 ASR 槽不能借用实时供应商。");
        ChangeAsrSelection(providers, AsrId);
        AssertModeSelection(page, assistantEnabled: false);
        Assert.AreEqual(AsrEngineKind.Provider, page.Draft.AsrEngine);
        Assert.AreEqual("model-a", (await ReadRowAsync(providers, "model")).Text);
        AssertEmptyAsr(settings.Current, store);
        return page;
    }

    private static void ChangeAsrSelection(ProviderSettingsViewModel providers, string id)
    {
        Assert.AreNotEqual(providers.Selected?.Id, id);
        var notified = false;
        void OnChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(providers.Selected))
            {
                notified = true;
            }
        }

        providers.PropertyChanged += OnChanged;
        try
        {
            providers.Selected = providers.Providers.Single(p => p.Id == id);
        }
        finally
        {
            providers.PropertyChanged -= OnChanged;
        }

        Assert.IsTrue(notified, "真实改选必须发出 Selected 变更通知。");
        Assert.AreEqual(id, providers.Selected?.Id);
    }

    private static async Task SaveInProcessAsync(SettingsViewModel page, IAppSettings settings, SlotFieldStore store)
    {
        Assert.AreEqual(AsrEngineKind.Provider, page.Draft.AsrEngine);
        page.Draft.AsrEngine = AsrEngineKind.InProcess;
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(page.SaveFailed, page.SaveErrorMessage);
        Assert.AreEqual(AsrEngineKind.InProcess, settings.Current.Asr.Engine);
        // Reload 会发出 Changed；两次保存之间不重载或重建页面。
        AssertEmptyAsr(settings.Current, store);
    }

    /// <summary>
    /// 「初始空 ASR 槽、全程未选供应商」用例的保存路径：按不复活空值的基线，引擎本就是进程内，
    /// 不存在「先在供应商再切回」的切换，因此不像 <see cref="SaveInProcessAsync"/> 那样断言初始引擎为供应商；
    /// 保存结果与空槽断言保持同等强度。
    /// </summary>
    private static async Task SaveEmptyInProcessAsync(SettingsViewModel page, IAppSettings settings, SlotFieldStore store)
    {
        Assert.AreEqual(AsrEngineKind.InProcess, page.Draft.AsrEngine, "空 ASR 槽不得推断出供应商，引擎应保持进程内。");
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(page.SaveFailed, page.SaveErrorMessage);
        Assert.AreEqual(AsrEngineKind.InProcess, settings.Current.Asr.Engine);
        // Reload 会发出 Changed；两次保存之间不重载或重建页面。
        AssertEmptyAsr(settings.Current, store);
    }

    private static async Task SaveProviderAndReopenAsync(
        SettingsViewModel page, IAppSettings settings, SlotFieldStore store, string expectedId, string model)
    {
        var providers = page.ProviderSettings;
        Assert.IsNotNull(providers);
        page.Draft.AsrEngine = AsrEngineKind.Provider;
        Assert.AreEqual(expectedId, providers.Selected?.Id, "同页切回时必须保留当前可见的 ASR 选择。");
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(page.SaveFailed, page.SaveErrorMessage);
        AssertStoredSlots(settings.Current, false, expectedId, RealtimeId);
        Assert.AreEqual(expectedId, providers.Selected?.Id);
        Assert.AreEqual(model, (await ReadRowAsync(providers, "model")).Text);
        AssertCycleFields(store);

        AssertStoredSlots(settings.Reload(), false, expectedId, RealtimeId);
        var (reopened, restored) = OpenWithFields(settings, store);
        AssertModeSelection(reopened, false, expectedId);
        Assert.AreEqual(AsrEngineKind.Provider, reopened.Draft.AsrEngine);
        Assert.AreEqual(model, (await ReadRowAsync(restored, "model")).Text);
        AssertCycleFields(store);
    }

    private static async Task SaveEmptyProviderAndReopenAsync(SettingsViewModel page, IAppSettings settings, SlotFieldStore store)
    {
        var providers = page.ProviderSettings;
        Assert.IsNotNull(providers);
        page.Draft.AsrEngine = AsrEngineKind.Provider;
        Assert.IsNull(providers.Selected, "未发生真实供应商选择时，同页切回不得凭空选中供应商。");
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(page.SaveFailed, page.SaveErrorMessage);
        AssertEmptyAsr(settings.Current, store);
        Assert.IsNull(providers.Selected);
        AssertCycleFields(store);

        // Reload 会重建配置状态；这里只核对持久化为空，不把 reload 结果解释成清除意图。
        AssertEmptyAsr(settings.Reload(), store);
        var (reopened, restored) = OpenWithFields(settings, store);
        Assert.AreEqual(AsrEngineKind.Provider, reopened.Draft.AsrEngine);
        Assert.IsNull(restored.Selected);
        AssertCycleFields(store);
    }

    private static void AssertEmptyAsr(AppOptions saved, SlotFieldStore store)
    {
        Assert.AreEqual(string.Empty, saved.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(RealtimeId, saved.Provider.ActiveFor(ProviderSlot.Realtime));
        AssertCycleFields(store);
    }

    private static void AssertCycleFields(SlotFieldStore store)
    {
        Assert.AreEqual("model-a", store.Read(Descriptor(AsrId, ProviderSlot.Asr)).Values["model"]);
        Assert.AreEqual("model-b", store.Read(Descriptor(OtherAsrId, ProviderSlot.Asr)).Values["model"]);
        Assert.AreEqual("voice-a", store.Read(Descriptor(RealtimeId, ProviderSlot.Realtime)).Values["voiceId"]);
        Assert.AreEqual(0, store.Writes.Count, "切换引擎或供应商不得写入未编辑的参数。");
    }
}
