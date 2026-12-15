using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 所选供应商已不可用或移除时的状态文案按「是否涉及听写回退」分级：
/// 只有听写槽位缺失且引擎走语音供应商才说回退开关的后果，回退关闭时不得宣称回落到进程内推理；
/// 仅实时槽位缺失或引擎不走供应商时用中性文案。文案全部取自 <see cref="ProviderSettingsText"/>。
/// </summary>
public sealed partial class ProviderSlotSaveTests
{
    private const string GoneProviderId = "gone";

    /// <summary>asr 槽位缺失、引擎走语音供应商且回退开启：提示回落到进程内推理。</summary>
    [TestMethod]
    public async Task 供应商缺失且回退开启时提示回落进程内推理()
    {
        var settings = CreateSettings();
        await SeedAsync(settings, settings.Current with
        {
            Asr = settings.Current.Asr with { Engine = AsrEngineKind.Provider, AllowLocalFallback = true },
            Provider = settings.Current.Provider.WithActive(ProviderSlot.Asr, GoneProviderId),
        });

        var providers = new ProviderSettingsViewModel(new FakeRegistry(), new FakeStore(), new FakeCli(), new FakeStream(), settings);
        providers.Refresh();

        Assert.AreEqual(ProviderSettingsText.SelectionMissing, providers.StatusText);
        Assert.IsTrue(providers.StatusFailed);
    }

    /// <summary>asr 槽位缺失、引擎走语音供应商且回退关闭：必须说直接报错，不得出现「回落」或「回退」。</summary>
    [TestMethod]
    public async Task 供应商缺失且回退关闭时提示直接报错()
    {
        var settings = CreateSettings();
        await SeedAsync(settings, settings.Current with
        {
            Asr = settings.Current.Asr with { Engine = AsrEngineKind.Provider, AllowLocalFallback = false },
            Provider = settings.Current.Provider.WithActive(ProviderSlot.Asr, GoneProviderId),
        });

        var providers = new ProviderSettingsViewModel(new FakeRegistry(), new FakeStore(), new FakeCli(), new FakeStream(), settings);
        providers.Refresh();

        Assert.AreEqual(ProviderSettingsText.SelectionMissingNoFallback, providers.StatusText);
        Assert.IsFalse(providers.StatusText.Contains("回落", StringComparison.Ordinal), "回退关闭时不得宣称回落");
        Assert.IsFalse(providers.StatusText.Contains("回退", StringComparison.Ordinal), "回退关闭时不得提回退");
        Assert.IsTrue(providers.StatusFailed);
    }

    /// <summary>仅 realtime 槽位缺失（asr 为空）：实时槽位与听写回退无关，只能用中性文案，不得出现「回落」。</summary>
    [TestMethod]
    public async Task 仅实时供应商缺失时用中性文案()
    {
        var settings = CreateSettings();
        await SeedAsync(settings, settings.Current with
        {
            Asr = settings.Current.Asr with { Engine = AsrEngineKind.InProcess },
            Provider = settings.Current.Provider.WithActive(ProviderSlot.Realtime, GoneProviderId),
        });

        var providers = new ProviderSettingsViewModel(new FakeRegistry(), new FakeStore(), new FakeCli(), new FakeStream(), settings);
        providers.Refresh();

        Assert.AreEqual(string.Empty, settings.Current.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(ProviderSettingsText.SelectionMissingNeutral, providers.StatusText);
        Assert.IsFalse(providers.StatusText.Contains("回落", StringComparison.Ordinal), "仅实时槽位缺失时不得宣称回落");
        Assert.IsTrue(providers.StatusFailed);
    }

    /// <summary>asr 槽位缺失但引擎不是语音供应商（InProcess）：不涉及听写回退语义，用中性文案。</summary>
    [TestMethod]
    public void 引擎非供应商时槽位缺失用中性文案()
    {
        // 引擎为 InProcess 时 JsonAppSettings.SaveAsync 会把 asr 槽位当残留清掉，
        // 这里用内存配置对象保留「有 asr 选择但引擎不走供应商」这一状态。
        var options = new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.InProcess },
            Provider = new ProviderOptions().WithActive(ProviderSlot.Asr, GoneProviderId),
        };
        var settings = new FakeSettings(options);

        var providers = new ProviderSettingsViewModel(new FakeRegistry(), new FakeStore(), new FakeCli(), new FakeStream(), settings);
        providers.Refresh();

        Assert.AreEqual(ProviderSettingsText.SelectionMissingNeutral, providers.StatusText);
        Assert.IsFalse(providers.StatusText.Contains("回落", StringComparison.Ordinal), "引擎非供应商时不得宣称回落");
        Assert.IsTrue(providers.StatusFailed);
    }

    private static Task SeedAsync(IAppSettings settings, AppOptions options) =>
        settings.SaveAsync(options, CancellationToken.None);

    private sealed class FakeSettings : IAppSettings
    {
        public FakeSettings(AppOptions initial) => Current = initial;

        public AppOptions Current { get; private set; }

        public event EventHandler<AppOptions>? Changed
        {
            add { }
            remove { }
        }

        public AppOptions Reload() => Current;

        public Task SaveAsync(AppOptions options, CancellationToken ct)
        {
            Current = options;
            return Task.CompletedTask;
        }
    }
}
