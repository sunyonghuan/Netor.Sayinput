using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 保存时释放进程内推理宿主（01-工作模式与推理引擎 §4.3）。回归背景：
/// 用户把引擎改成纯线上后，本地大模型的显存仍被占着，任务管理器里看不出为什么，
/// 只能重启程序。判据统一由 <see cref="Netor.Sayinput.Domain.Logic.InferenceTopology"/> 给出。
/// </summary>
[TestClass]
public sealed class SettingsInferenceReleaseTests
{
    /// <summary>本地/混合 → 纯线上：必须立刻释放一次，并告诉用户显存已归还。</summary>
    [TestMethod]
    public async Task Save_LeavingLocalForPureOnline_UnloadsOnce()
    {
        var settings = new FakeSettings(MixedOptions());
        var host = new FakeHost();
        var viewModel = Create(settings, host);

        viewModel.Draft.AsrAllowLocalFallback = false;
        viewModel.Draft.PolishEngine = PolishEngineKind.Online;
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.AreEqual(1, host.UnloadCount, "不再需要进程内宿主时必须释放一次显存");
        Assert.IsTrue(viewModel.HasInferenceReleaseMessage, "释放后要说明显存已归还");
        Assert.IsFalse(viewModel.SaveFailed, "释放成功不该被当成保存失败");
    }

    /// <summary>本来就是纯线上，只改了别的字段：不该碰宿主。</summary>
    [TestMethod]
    public async Task Save_StayingPureOnline_DoesNotUnload()
    {
        var settings = new FakeSettings(PureOnlineOptions());
        var host = new FakeHost();
        var viewModel = Create(settings, host);

        viewModel.Draft.PolishMinConfidence = 0.5;
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.AreEqual(0, host.UnloadCount, "拓扑没变就不该动显存");
        Assert.IsFalse(viewModel.HasInferenceReleaseMessage, "没释放就不该显示释放提示");
    }

    /// <summary>纯线上 → 本地：DI 里的宿主实例换不掉，只能提示重启。</summary>
    [TestMethod]
    public async Task Save_EnteringLocalFromPureOnline_KeepsRestartHint()
    {
        var settings = new FakeSettings(PureOnlineOptions());
        var host = new FakeHost();
        var viewModel = Create(settings, host);

        viewModel.Draft.PolishEngine = PolishEngineKind.Local;
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.AreEqual(0, host.UnloadCount, "反向切换不需要释放，宿主本来就没加载");
        Assert.IsTrue(viewModel.ShowInferenceRestartHint, "换不掉 DI 实例时必须提示重启");
    }

    /// <summary>释放抛异常时配置已落盘，不能报保存失败，但要说清释放没成功。</summary>
    [TestMethod]
    public async Task Save_UnloadThrows_StillSucceedsAndKeepsConfig()
    {
        var settings = new FakeSettings(MixedOptions());
        var host = new FakeHost { ThrowOnUnload = true };
        var viewModel = Create(settings, host);

        viewModel.Draft.AsrAllowLocalFallback = false;
        viewModel.Draft.PolishEngine = PolishEngineKind.Online;
        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(viewModel.SaveFailed, "配置已写入，释放失败不该让用户以为没保存");
        Assert.AreEqual(PolishEngineKind.Online, settings.Current.Polish.Engine, "新配置必须留在盘上");
        Assert.AreEqual(SettingLabels.InferenceReleaseFailed, viewModel.InferenceReleaseMessage);
    }

    /// <summary>混合拓扑：供应商转写允许回落本地，整理走本地。</summary>
    private static AppOptions MixedOptions() => new()
    {
        Asr = new AsrOptions { Engine = AsrEngineKind.Provider, AllowLocalFallback = true },
        Polish = new PolishOptions
        {
            Engine = PolishEngineKind.Local,
            OnlineBaseUrl = "https://api.example.com/v1",
            OnlineApiKey = "sk-test",
        },
    };

    /// <summary>纯线上拓扑：供应商转写不允许回落，整理走线上。</summary>
    private static AppOptions PureOnlineOptions() => new()
    {
        Asr = new AsrOptions { Engine = AsrEngineKind.Provider, AllowLocalFallback = false },
        Polish = new PolishOptions
        {
            Engine = PolishEngineKind.Online,
            OnlineBaseUrl = "https://api.example.com/v1",
            OnlineApiKey = "sk-test",
        },
    };

    private static SettingsViewModel Create(IAppSettings settings, IInferenceHost host) =>
        new(
            settings,
            new NoopSource(),
            new NoopHotkey(),
            new NoopAutostart(),
            new NoopProbe(),
            settings.Current.Asr,
            host,
            new NoopTerms());

    /// <summary>只关心卸载次数与抛错开关，其余成员按接口最小实现。</summary>
    private sealed class FakeHost : IInferenceHost
    {
        public int UnloadCount { get; private set; }

        public bool ThrowOnUnload { get; init; }

        public ComputeBackend? ActiveBackend => null;

        public string ActiveDetail => string.Empty;

        public event EventHandler? BackendChanged
        {
            add { }
            remove { }
        }

        public EngineState State => EngineState.Unloaded;

        public Task LoadAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task UnloadAsync(CancellationToken ct)
        {
            UnloadCount++;
            return ThrowOnUnload
                ? Task.FromException(new InvalidOperationException("显存释放失败"))
                : Task.CompletedTask;
        }

        public Task<HostedInferenceResult> InvokeAsync(InferenceRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync() => default;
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
