using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// <see cref="ProviderSlotSaveTests"/> 用的测试替身，从主文件移出以控制单文件行数。
/// </summary>
public sealed partial class ProviderSlotSaveTests
{
    private sealed class FakeRegistry : IProviderRegistry
    {
        public IReadOnlyList<RegisteredProvider> Scan() =>
        [
            new() { Descriptor = Descriptor(AsrId, ProviderSlot.Asr), Availability = ProviderAvailability.Available },
            new() { Descriptor = Descriptor(RealtimeId, ProviderSlot.Realtime), Availability = ProviderAvailability.Available },
        ];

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
    /// 语音供应商子进程替身。默认按「重启后进入 Ready」模拟正常基线，
    /// 让槽位 / 模式 / 草稿持久化类用例不因重启失败而被误判为保存失败；
    /// 重启相关用例通过 <see cref="NextState"/> 与 <see cref="ThrowOnStart"/> 构造失败场景。
    /// </summary>
    private sealed class FakeStream : ISpeechStreamClient
    {
        /// <summary>下一次 <see cref="StartAsync"/> 之后进入的状态；默认 <see cref="ProcessState.Ready"/>。</summary>
        public ProcessState NextState { get; set; } = ProcessState.Ready;

        /// <summary>为 true 时 <see cref="StartAsync"/> 抛 <see cref="SpeechStreamStartException"/>。</summary>
        public bool ThrowOnStart { get; set; }

        /// <summary><see cref="StartAsync"/> 被调用的次数，用于断言重启只发生预期次数。</summary>
        public int StartCount { get; private set; }

        public ProcessState State { get; private set; } = ProcessState.Stopped;

        public string? StatusMessage { get; set; }

        public Task StartAsync(ProviderDescriptor provider, CancellationToken cancellationToken)
        {
            StartCount++;
            if (ThrowOnStart)
            {
                throw new SpeechStreamStartException("子进程启动失败（测试）");
            }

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
