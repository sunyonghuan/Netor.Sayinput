using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 输入设备即存即生效（FR-AUDIO-07）。回归背景：保存只写 config.json，不重开采集，
/// 用户换了设备必须重启程序才生效，而界面上完全看不出来。
/// </summary>
[TestClass]
public sealed class SettingsDeviceSwitchTests
{
    [TestMethod]
    public async Task 保存换了输入设备会重启采集()
    {
        var settings = new MemorySettings();
        var capture = new RecordingCapture();
        var viewModel = Create(settings, capture);

        viewModel.Draft.InputDevice = "mic-2";
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.AreEqual(1, capture.Switches.Count, "换了设备必须切一次采集");
        Assert.AreEqual("mic-2", capture.Switches[0]);
        Assert.IsFalse(viewModel.DeviceSwitchFailed);
    }

    [TestMethod]
    public async Task 设备没变就不重开采集()
    {
        var settings = new MemorySettings();
        var capture = new RecordingCapture();
        var viewModel = Create(settings, capture);

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.AreEqual(0, capture.Switches.Count, "设备没变时不该打断正在进行的录音");
    }

    /// <summary>
    /// 设备切换失败的新基线：主配置已经落盘，但保存必须报 <see cref="SettingsViewModel.SaveFailed"/>，
    /// 不能让用户以为「设备已生效」；同时保留用户选择，采集切换失败标记照常亮起。
    /// 本页未接入供应商区（providers: null），重启分支不涉及；设备切换失败「不重启供应商」的断言见
    /// <c>ProviderSlotSaveTests.RestartRetry.cs</c>。
    /// </summary>
    [TestMethod]
    public async Task 切换失败报保存失败但保留设备选择()
    {
        var settings = new MemorySettings();
        var capture = new RecordingCapture { ThrowOnSwitch = true };
        var viewModel = Create(settings, capture);
        int succeeded = 0;
        viewModel.SaveSucceeded += (_, _) => succeeded++;

        viewModel.Draft.InputDevice = "mic-9";
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsTrue(viewModel.SaveFailed, "主配置已保存但设备切换失败，必须报保存失败，不能报成功");
        Assert.AreEqual(0, succeeded, "设备切换失败不得触发保存成功提示");
        Assert.IsTrue(viewModel.DeviceSwitchFailed);
        Assert.AreEqual("mic-9", settings.Current.Audio.InputDevice, "用户的选择必须保留在主配置里");
    }

    private static SettingsViewModel Create(IAppSettings settings, IAudioCapture capture) =>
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
            models: null,
            capture: capture);

    private sealed class MemorySettings : IAppSettings
    {
        public AppOptions Current { get; private set; } = new();

        public event EventHandler<AppOptions>? Changed;

        public AppOptions Reload() => Current;

        public Task SaveAsync(AppOptions options, CancellationToken ct)
        {
            Current = options;
            Changed?.Invoke(this, options);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingCapture : IAudioCapture
    {
        public bool ThrowOnSwitch { get; init; }

        public List<string?> Switches { get; } = [];

        public bool IsRunning => true;

        public bool PttGate { get; set; }

        public bool KeywordSpottingEnabled { get; set; }

        public bool ContinuousUplinkEnabled { get; set; }

        public IReadOnlyList<AudioDevice> EnumerateDevices() => [new("mic-1", "麦克风 1", true)];

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public Task SwitchDeviceAsync(string? deviceId, CancellationToken ct)
        {
            if (ThrowOnSwitch)
            {
                throw new AudioDeviceUnavailableException("设备已移除。", new InvalidOperationException("test"));
            }

            Switches.Add(deviceId);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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
