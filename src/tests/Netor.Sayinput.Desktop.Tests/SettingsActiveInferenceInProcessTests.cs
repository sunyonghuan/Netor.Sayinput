using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 「当前引擎」状态行：引擎为进程内但本次启动没有创建进程内宿主时（启动时是供应商或 HTTP），
/// 只能提示重启后生效，不得显示成「外部 HTTP 服务」。
/// </summary>
[TestClass]
public sealed class SettingsActiveInferenceInProcessTests
{
    [TestMethod]
    public async Task 引擎进程内且无宿主时提示重启而非外部HTTP()
    {
        var settings = CreateSettings(AsrEngineKind.InProcess);
        var viewModel = CreateViewModel(settings);

        Assert.AreEqual(SettingLabels.ActiveInferenceInProcessPending, viewModel.ActiveInferenceText);
        Assert.IsFalse(
            viewModel.ActiveInferenceText.Contains("HTTP", StringComparison.Ordinal),
            "进程内引擎不得显示成外部 HTTP 服务");
    }

    [TestMethod]
    public async Task 引擎为HTTP时仍显示外部HTTP()
    {
        var settings = CreateSettings(AsrEngineKind.Http);
        var viewModel = CreateViewModel(settings);

        Assert.AreEqual(SettingLabels.ActiveInferenceExternal, viewModel.ActiveInferenceText);
    }

    private static JsonAppSettings CreateSettings(AsrEngineKind engine)
    {
        var settings = new JsonAppSettings(
            Path.Combine(Path.GetTempPath(), "sayinput-active-text-tests", Guid.NewGuid().ToString("N"), "config.json"),
            migrators: [],
            NullLogger<JsonAppSettings>.Instance);
        settings.SaveAsync(settings.Current with
        {
            Asr = settings.Current.Asr with { Engine = engine },
        }, CancellationToken.None).GetAwaiter().GetResult();
        return settings;
    }

    private static SettingsViewModel CreateViewModel(IAppSettings settings) =>
        new(
            settings,
            new NoopSource(),
            new NoopHotkey(),
            new NoopAutostart(),
            new NoopProbe(),
            settings.Current.Asr,
            host: null,
            new NoopTerms(),
            providers: null,
            models: null);

    private sealed class NoopSource : IAudioSource
    {
        public bool IsRunning => false;

        public string? ActiveDeviceId => null;

        public IReadOnlyList<AudioDevice> EnumerateDevices() => [];

        public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoopHotkey : IGlobalHotkey
    {
        public event EventHandler? AvailabilityChanged { add { } remove { } }

        public event EventHandler<HotkeyChordCapturedEventArgs>? ChordCaptured { add { } remove { } }

        public HotkeyAvailability Availability => HotkeyAvailability.Ready;

        public string? UnavailableReason => null;

        public string StatusText => string.Empty;

        public bool CanOpenPermissionSettings => false;

        public void OpenPermissionSettings() { }

        public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void ArmChordCapture() { }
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
        public Task<StaticTermDocument> ReadAsync(CancellationToken ct) => Task.FromResult(new StaticTermDocument());

        public Task<StaticTermWriteResult> SaveAsync(string editorText, CancellationToken ct) =>
            Task.FromResult(new StaticTermWriteResult());
    }
}
