using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 设置页「模式」页当前引擎说明。回归背景：回退开关关闭时仍显示「自动回落到进程内推理」，
/// 与实际行为相反，会让人误以为供应商不可用还有兜底。
/// </summary>
[TestClass]
public sealed class SettingsActiveInferenceTextTests
{
    private const string ProviderId = "mosslive";
    private const string AutoFallback = "自动回落";

    /// <summary>回退开启 + 已选供应商：保持原说明。</summary>
    [TestMethod]
    public void Provider_FallbackOn_Selected_ShowsAutoFallback()
    {
        var viewModel = Create(allowLocalFallback: true, providerId: ProviderId);

        Assert.AreEqual(
            SettingLabels.ActiveInferenceProvider(ProviderId),
            viewModel.ActiveInferenceText);
    }

    /// <summary>回退开启 + 未选供应商：保持原说明。</summary>
    [TestMethod]
    public void Provider_FallbackOn_Pending_ShowsPendingFallback()
    {
        var viewModel = Create(allowLocalFallback: true, providerId: string.Empty);

        Assert.AreEqual(
            SettingLabels.ActiveInferenceProviderPending,
            viewModel.ActiveInferenceText);
    }

    /// <summary>回退关闭 + 已选供应商：必须说明直接报错，不得宣称自动回落。</summary>
    [TestMethod]
    public void Provider_FallbackOff_Selected_ShowsDirectError()
    {
        var viewModel = Create(allowLocalFallback: false, providerId: ProviderId);

        Assert.AreEqual(
            SettingLabels.ActiveInferenceProviderNoFallback(ProviderId),
            viewModel.ActiveInferenceText);
        Assert.IsFalse(viewModel.ActiveInferenceText.Contains(AutoFallback, StringComparison.Ordinal), "回退关闭时不得宣称自动回落");
    }

    /// <summary>回退关闭 + 未选供应商：必须说明回退已关闭、转写直接报错。</summary>
    [TestMethod]
    public void Provider_FallbackOff_Pending_ShowsDirectError()
    {
        var viewModel = Create(allowLocalFallback: false, providerId: string.Empty);

        Assert.AreEqual(
            SettingLabels.ActiveInferenceProviderPendingNoFallback,
            viewModel.ActiveInferenceText);
        Assert.IsFalse(viewModel.ActiveInferenceText.Contains(AutoFallback, StringComparison.Ordinal), "回退关闭时不得宣称自动回落");
    }

    private static SettingsViewModel Create(bool allowLocalFallback, string providerId)
    {
        var options = new AppOptions
        {
            Asr = new AsrOptions
            {
                Engine = AsrEngineKind.Provider,
                AllowLocalFallback = allowLocalFallback,
            },
            Provider = new ProviderOptions().WithActive(ProviderSlot.Asr, providerId),
        };
        var settings = new FakeSettings(options);
        return new SettingsViewModel(
            settings,
            new NoopSource(),
            new NoopHotkey(),
            new NoopAutostart(),
            new NoopProbe(),
            options.Asr,
            host: null,
            new NoopTerms());
    }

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

    private sealed class NoopSource : IAudioSource
    {
        public bool IsRunning => false;

        public string? ActiveDeviceId => null;

        public IReadOnlyList<AudioDevice> EnumerateDevices() => [];

        public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct) =>
            Task.CompletedTask;

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoopHotkey : IGlobalHotkey
    {
        public event EventHandler? AvailabilityChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<HotkeyChordCapturedEventArgs>? ChordCaptured
        {
            add { }
            remove { }
        }

        public HotkeyAvailability Availability => HotkeyAvailability.Ready;

        public string? UnavailableReason => null;

        public string StatusText => string.Empty;

        public bool CanOpenPermissionSettings => false;

        public void OpenPermissionSettings()
        {
        }

        public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void ArmChordCapture()
        {
        }
    }

    private sealed class NoopAutostart : IAutostart
    {
        public AutostartApplyResult Apply(bool enabled) => AutostartApplyResult.Ok();
    }

    private sealed class NoopProbe : IComputeDeviceProbe
    {
        public IReadOnlyList<GpuDeviceInfo> Enumerate() => [];
    }

    private sealed class NoopTerms : IStaticTermStore
    {
        public Task<StaticTermDocument> ReadAsync(CancellationToken ct) =>
            Task.FromResult(new StaticTermDocument());

        public Task<StaticTermWriteResult> SaveAsync(string editorText, CancellationToken ct) =>
            Task.FromResult(new StaticTermWriteResult());
    }
}
