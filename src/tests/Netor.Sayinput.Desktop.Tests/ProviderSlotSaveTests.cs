using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 设置页按所选供应商的槽位写入对应的 <c>provider.active.*</c> 键（09-配置与槽位契约 §1）：
/// realtime 只写 <c>provider.active.realtime</c>，asr 写 <c>provider.active.asr</c> 并切换引擎。
/// 保存后用真实的 <see cref="JsonAppSettings"/> 重新加载配置断言键值。
/// </summary>
[TestClass]
public sealed partial class ProviderSlotSaveTests
{
    private const string AsrId = "dicta";
    private const string RealtimeId = "echo";

    private string? _directory;

    [TestInitialize]
    public void Initialize()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sayinput-slot-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (_directory is not null && Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [TestMethod]
    public async Task 选用实时供应商只写realtime键不动asr键与引擎()
    {
        var settings = CreateSettings();
        var (viewModel, providers) = CreateViewModel(settings);

        providers.Selected = providers.Providers.Single(p => p.Id == RealtimeId);

        Assert.AreEqual(AsrEngineKind.InProcess, viewModel.Draft.AsrEngine, "选实时供应商不应把听写引擎草稿切到供应商");

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(viewModel.SaveFailed, viewModel.SaveErrorMessage);

        var reloaded = settings.Reload();
        Assert.AreEqual(RealtimeId, reloaded.Provider.ActiveFor(ProviderSlot.Realtime));
        Assert.AreEqual(string.Empty, reloaded.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(AsrEngineKind.InProcess, reloaded.Asr.Engine);

        // 重新打开设置页时，下拉应回到刚保存的实时供应商。
        var reopened = new ProviderSettingsViewModel(new FakeRegistry(), new FakeStore(), new FakeCli(), new FakeStream(), settings);
        reopened.Refresh();
        Assert.AreEqual(RealtimeId, reopened.Selected?.Id);
        Assert.AreEqual("provider.active.realtime", reopened.ActiveKeyText);
    }

    [TestMethod]
    public async Task 选用识别供应商写asr键并把引擎切到供应商()
    {
        var settings = CreateSettings();
        var (viewModel, providers) = CreateViewModel(settings);

        providers.Selected = providers.Providers.Single(p => p.Id == AsrId);

        Assert.AreEqual(AsrEngineKind.Provider, viewModel.Draft.AsrEngine);

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(viewModel.SaveFailed, viewModel.SaveErrorMessage);

        var reloaded = settings.Reload();
        Assert.AreEqual(AsrId, reloaded.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(AsrEngineKind.Provider, reloaded.Asr.Engine);
        Assert.AreEqual(string.Empty, reloaded.Provider.ActiveFor(ProviderSlot.Realtime));
    }

    [TestMethod]
    public void 当前键名随所选槽位切换()
    {
        var settings = CreateSettings();
        var providers = new ProviderSettingsViewModel(new FakeRegistry(), new FakeStore(), new FakeCli(), new FakeStream(), settings);
        var notified = new List<string?>();
        providers.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        providers.Refresh();
        Assert.IsNull(providers.Selected);
        Assert.AreEqual("provider.active.asr", providers.ActiveKeyText, "无选中项时显示 asr 键");

        providers.Selected = providers.Providers.Single(p => p.Id == RealtimeId);
        Assert.AreEqual("provider.active.realtime", providers.ActiveKeyText);

        providers.Selected = providers.Providers.Single(p => p.Id == AsrId);
        Assert.AreEqual("provider.active.asr", providers.ActiveKeyText);

        Assert.IsTrue(notified.Contains(nameof(ProviderSettingsViewModel.ActiveKeyText)));
    }

    /// <summary>
    /// 已有 asr 选择（引擎为供应商）时改选实时供应商：只写 realtime 键，asr 键与引擎保持原值。
    /// </summary>
    [TestMethod]
    public async Task 已有识别供应商时改选实时供应商不动asr键与引擎()
    {
        var settings = CreateSettings();
        var seeded = settings.Current with
        {
            Asr = settings.Current.Asr with { Engine = AsrEngineKind.Provider },
            Provider = settings.Current.Provider.WithActive(ProviderSlot.Asr, AsrId),
        };
        await settings.SaveAsync(seeded, CancellationToken.None);
        var (viewModel, providers) = CreateViewModel(settings);

        providers.Selected = providers.Providers.Single(p => p.Id == RealtimeId);
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(viewModel.SaveFailed, viewModel.SaveErrorMessage);

        var reloaded = settings.Reload();
        Assert.AreEqual(AsrId, reloaded.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(AsrEngineKind.Provider, reloaded.Asr.Engine);
        Assert.AreEqual(RealtimeId, reloaded.Provider.ActiveFor(ProviderSlot.Realtime));
    }

    /// <summary>
    /// 切换选择时，SelectedSlot 与 ActiveKeyText 每次各只通知一次，不能重复或遗漏。
    /// </summary>
    [TestMethod]
    public void 切换所选槽位时键名与槽位各通知一次()
    {
        var settings = CreateSettings();
        var providers = new ProviderSettingsViewModel(new FakeRegistry(), new FakeStore(), new FakeCli(), new FakeStream(), settings);
        providers.Refresh();
        var notified = new List<string?>();
        providers.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        providers.Selected = providers.Providers.Single(p => p.Id == RealtimeId);
        Assert.AreEqual(1, notified.Count(n => n == nameof(ProviderSettingsViewModel.ActiveKeyText)), "切到 realtime 时 ActiveKeyText 应通知一次");
        Assert.AreEqual(1, notified.Count(n => n == nameof(ProviderSettingsViewModel.SelectedSlot)), "切到 realtime 时 SelectedSlot 应通知一次");
        Assert.AreEqual(ProviderSlot.Realtime, providers.SelectedSlot);

        notified.Clear();
        providers.Selected = providers.Providers.Single(p => p.Id == AsrId);
        Assert.AreEqual(1, notified.Count(n => n == nameof(ProviderSettingsViewModel.ActiveKeyText)), "切回 asr 时 ActiveKeyText 应通知一次");
        Assert.AreEqual(1, notified.Count(n => n == nameof(ProviderSettingsViewModel.SelectedSlot)), "切回 asr 时 SelectedSlot 应通知一次");
        Assert.AreEqual(ProviderSlot.Asr, providers.SelectedSlot);
    }

    /// <summary>
    /// 助理关闭时选实时供应商并保存：必须拒绝，不能出现「提示成功、选择却被自愈清掉」。
    /// </summary>
    [TestMethod]
    public async Task 助理关闭时选实时供应商保存被拒绝且配置不变()
    {
        var settings = CreateSettings(assistantEnabled: false);
        var before = settings.Current.Provider.ActiveFor(ProviderSlot.Realtime);
        var (viewModel, providers) = CreateViewModel(settings);

        providers.Selected = providers.Providers.Single(p => p.Id == RealtimeId);
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsTrue(viewModel.SaveFailed, "助理关闭时选实时供应商不应保存成功");
        Assert.IsFalse(string.IsNullOrEmpty(viewModel.SaveErrorMessage), "拒绝保存必须给出可读原因");
        StringAssert.Contains(viewModel.SaveErrorMessage, "助理");

        var reloaded = settings.Reload();
        Assert.AreEqual(before, reloaded.Provider.ActiveFor(ProviderSlot.Realtime), "realtime 选择必须保持保存前的值");
        Assert.AreEqual(string.Empty, reloaded.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(AsrEngineKind.InProcess, reloaded.Asr.Engine);
        Assert.IsFalse(reloaded.Assistant.Enabled, "页面保存不得顺手改写 assistant.enabled");
    }

    /// <summary>
    /// 前置校验只针对 realtime 槽位：助理关闭时选识别供应商照常保存，行为不变。
    /// </summary>
    [TestMethod]
    public async Task 助理关闭时选识别供应商仍保存成功()
    {
        var settings = CreateSettings(assistantEnabled: false);
        var (viewModel, providers) = CreateViewModel(settings);

        providers.Selected = providers.Providers.Single(p => p.Id == AsrId);
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(viewModel.SaveFailed, viewModel.SaveErrorMessage);

        var reloaded = settings.Reload();
        Assert.AreEqual(AsrId, reloaded.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(AsrEngineKind.Provider, reloaded.Asr.Engine);
        Assert.AreEqual(string.Empty, reloaded.Provider.ActiveFor(ProviderSlot.Realtime));
        Assert.IsFalse(reloaded.Assistant.Enabled);
    }

    /// <summary>
    /// 助理关闭且配置里已有 realtime 选择时再选实时供应商保存：拒绝，旧值原样保留。
    /// </summary>
    [TestMethod]
    public async Task 助理关闭时已有实时选择保持原值()
    {
        var settings = CreateSettings(assistantEnabled: false);
        var (viewModel, providers) = CreateViewModel(settings);

        providers.Selected = providers.Providers.Single(p => p.Id == RealtimeId);
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsTrue(viewModel.SaveFailed, viewModel.SaveErrorMessage);

        var reloaded = settings.Reload();
        Assert.AreEqual(string.Empty, reloaded.Provider.ActiveFor(ProviderSlot.Realtime));
    }

    /// <summary>助理开启时选实时供应商保存成功，realtime 选择写入新值。</summary>
    [TestMethod]
    public async Task 助理开启时选实时供应商保存成功()
    {
        var settings = CreateSettings();
        var (viewModel, providers) = CreateViewModel(settings);

        providers.Selected = providers.Providers.Single(p => p.Id == RealtimeId);
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(viewModel.SaveFailed, viewModel.SaveErrorMessage);

        var reloaded = settings.Reload();
        Assert.AreEqual(RealtimeId, reloaded.Provider.ActiveFor(ProviderSlot.Realtime));
        Assert.AreEqual(string.Empty, reloaded.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.IsTrue(reloaded.Assistant.Enabled);
    }

    private JsonAppSettings CreateSettings(bool assistantEnabled = true)
    {
        var settings = new JsonAppSettings(
            Path.Combine(_directory!, "config.json"),
            migrators: [],
            NullLogger<JsonAppSettings>.Instance);

        // 助理关闭时 ProviderSelectionCleanup 会把 realtime 选择当残留清掉，这里按契约打开助理。
        settings.SaveAsync(settings.Current with { Assistant = new AssistantOptions { Enabled = assistantEnabled } }, CancellationToken.None)
            .GetAwaiter().GetResult();
        return settings;
    }

    private static (SettingsViewModel ViewModel, ProviderSettingsViewModel Providers) CreateViewModel(IAppSettings settings)
    {
        var providers = new ProviderSettingsViewModel(new FakeRegistry(), new FakeStore(), new FakeCli(), new FakeStream(), settings);
        var viewModel = new SettingsViewModel(
            settings,
            new NoopSource(),
            new NoopHotkey(),
            new NoopAutostart(),
            new NoopProbe(),
            settings.Current.Asr,
            host: null,
            new NoopTerms(),
            providers: providers,
            models: null);
        return (viewModel, providers);
    }

    private static ProviderDescriptor Descriptor(string id, ProviderSlot slot) => new()
    {
        Id = id,
        Name = id,
        Version = "1.0.0",
        Slot = slot,
        DirectoryPath = Path.Combine(Path.GetTempPath(), "speechs", id),
        Runtimes = [],
        Capabilities = new ProviderCapabilities(),
        Fields = [],
    };
}

