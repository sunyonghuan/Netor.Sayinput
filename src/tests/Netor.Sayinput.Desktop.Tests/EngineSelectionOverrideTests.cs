using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 设置页保存不得因为供应商下拉里残留的 asr 选择，把用户明确选择的「进程内」引擎
/// 改回「语音供应商」；引擎为供应商时选择照常写盘。
/// </summary>
[TestClass]
public sealed class EngineSelectionOverrideTests
{
    private const string AsrId = "dicta";

    [TestMethod]
    public async Task 引擎选进程内时保存不被改回供应商()
    {
        var (viewModel, providers) = await CreateAsync(asrEngine: AsrEngineKind.InProcess);

        providers.Selected = providers.Providers.Single(p => p.Id == AsrId);
        viewModel.Draft.AsrEngine = AsrEngineKind.InProcess;

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(viewModel.SaveFailed, viewModel.SaveErrorMessage);
        var reloaded = viewModel.Current;
        Assert.AreEqual(AsrEngineKind.InProcess, reloaded.Asr.Engine, "用户选了进程内，保存后不得被改回供应商");
        Assert.AreEqual(string.Empty, reloaded.Provider.ActiveFor(ProviderSlot.Asr), "引擎非供应商时 asr 选择应被清掉");
    }

    [TestMethod]
    public async Task 引擎选供应商时选择照常写盘()
    {
        var (viewModel, providers) = await CreateAsync(asrEngine: AsrEngineKind.Provider);

        providers.Selected = providers.Providers.Single(p => p.Id == AsrId);
        viewModel.Draft.AsrEngine = AsrEngineKind.Provider;

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(viewModel.SaveFailed, viewModel.SaveErrorMessage);
        var reloaded = viewModel.Current;
        Assert.AreEqual(AsrEngineKind.Provider, reloaded.Asr.Engine);
        Assert.AreEqual(AsrId, reloaded.Provider.ActiveFor(ProviderSlot.Asr));
    }

    private static async Task<(SettingsViewModel ViewModel, ProviderSettingsViewModel Providers)> CreateAsync(
        AsrEngineKind asrEngine)
    {
        var settings = new JsonAppSettings(
            Path.Combine(Path.GetTempPath(), "sayinput-engine-tests", Guid.NewGuid().ToString("N"), "config.json"),
            migrators: [],
            NullLogger<JsonAppSettings>.Instance);
        await settings.SaveAsync(settings.Current with
        {
            Asr = settings.Current.Asr with { Engine = asrEngine },
        }, CancellationToken.None);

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
        providers.Refresh();
        for (var wait = 0; wait < 100 && providers.Groups.Count == 0; wait++)
        {
            await Task.Delay(20);
        }

        return (viewModel, providers);
    }

    private sealed class FakeRegistry : IProviderRegistry
    {
        public IReadOnlyList<RegisteredProvider> Scan() =>
            [new() { Descriptor = Descriptor(AsrId, ProviderSlot.Asr), Availability = ProviderAvailability.Available }];

        public IReadOnlyList<RegisteredProvider> Providers => Scan();

        public ProviderDescriptor? Active(ProviderSlot slot) => null;

        public void SetActive(ProviderSlot slot, string? providerId)
        {
        }
    }

    private sealed class FakeStore : IProviderConfigStore
    {
        public ProviderConfigSnapshot Read(ProviderDescriptor provider) =>
            new() { Values = new Dictionary<string, object?>(), Existed = true };

        public bool TryWrite(ProviderDescriptor provider, IReadOnlyDictionary<string, object?> values, out string? error)
        {
            error = null;
            return true;
        }

        public string GetConfigPath(ProviderDescriptor provider) => Path.Combine(provider.DirectoryPath, "config.json");
    }

    private sealed class FakeCli : IProviderCliRunner
    {
        public Task<ProviderCommandResult> RunAsync(
            ProviderDescriptor provider,
            ProviderCommand command,
            string? value = null,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProviderCommandResult { Ok = true, ExitCode = 0, Message = string.Empty });
    }

    /// <summary>
    /// 语音供应商子进程替身。引擎选供应商的用例保存后会带新配置重启子进程（05 §6.2），
    /// 新基线下重启后 State 非 Ready 即报保存失败；本类只验证选择照常写盘，
    /// 因此默认按「重启后进入 Ready」模拟正常基线，需要时用 <see cref="NextState"/> 构造非 Ready 场景。
    /// </summary>
    private sealed class FakeStream : ISpeechStreamClient
    {
        /// <summary>下一次 <see cref="StartAsync"/> 之后进入的状态；默认 <see cref="ProcessState.Ready"/>。</summary>
        public ProcessState NextState { get; set; } = ProcessState.Ready;

        public ProcessState State { get; private set; } = ProcessState.Stopped;

        public string? StatusMessage => null;

        public Task StartAsync(ProviderDescriptor provider, CancellationToken cancellationToken)
        {
            State = NextState;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public IAsyncEnumerable<SpeechStreamEvent> StreamAsync(
            SpeechSessionOptions options,
            IAsyncEnumerable<ReadOnlyMemory<byte>> audio,
            CancellationToken cancellationToken) =>
            AsyncEnumerable.Empty<SpeechStreamEvent>();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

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
