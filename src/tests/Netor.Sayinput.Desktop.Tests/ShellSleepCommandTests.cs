using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.Realtime;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 托盘「立即休眠」与助理通话的接线（助理模式闭环修正 C）：
/// 助理通话进行中主状态机保持 Sleeping，原先只对 Listening 投递 IdleTimeoutEvent 的做法对通话无效。
/// </summary>
[TestClass]
public sealed class ShellSleepCommandTests
{
    [TestMethod]
    public async Task 助理通话活跃时_休眠调用挂断且不投递空闲事件()
    {
        var (shell, ingress, assistant) = Create(machine: Reach(AppState.Sleeping), isActive: true);

        shell.SleepCommand.Execute(null);
        await WaitUntilAsync(() => assistant.HangUpCalls > 0);

        Assert.AreEqual(1, assistant.HangUpCalls, "应结束助理会话");
        Assert.AreEqual(0, ingress.Events.Count, "助理通话中不得投递 IdleTimeoutEvent");
    }

    [TestMethod]
    public void 助理通话活跃时_主状态机为聆听也不投递空闲事件()
    {
        var (shell, ingress, assistant) = Create(machine: Reach(AppState.Listening), isActive: true);

        shell.SleepCommand.Execute(null);

        Assert.AreEqual(1, assistant.HangUpCalls);
        Assert.AreEqual(0, ingress.Events.Count);
    }

    [TestMethod]
    public void 助理不活跃时_聆听态投递空闲事件()
    {
        var (shell, ingress, assistant) = Create(machine: Reach(AppState.Listening), isActive: false);

        shell.SleepCommand.Execute(null);

        var idle = ingress.Events.OfType<IdleTimeoutEvent>().Single();
        Assert.AreEqual("tray", idle.Reason);
        Assert.AreEqual(0, assistant.HangUpCalls);
    }

    [TestMethod]
    public void 助理为空时_聆听态投递空闲事件()
    {
        var (shell, ingress, _) = Create(machine: Reach(AppState.Listening), isActive: null);

        shell.SleepCommand.Execute(null);

        Assert.AreEqual("tray", ingress.Events.OfType<IdleTimeoutEvent>().Single().Reason);
    }

    [TestMethod]
    public void 助理为空时_休眠态不投递事件()
    {
        var (shell, ingress, _) = Create(machine: Reach(AppState.Sleeping), isActive: null);

        shell.SleepCommand.Execute(null);

        Assert.AreEqual(0, ingress.Events.Count);
    }

    [TestMethod]
    public async Task 挂断抛出异常时_不冒到界面线程也不投递事件()
    {
        var (shell, ingress, assistant) = Create(machine: Reach(AppState.Sleeping), isActive: true);
        assistant.ThrowOnHangUp = true;

        shell.SleepCommand.Execute(null);
        await WaitUntilAsync(() => assistant.HangUpCalls > 0);
        await Task.Delay(50);

        Assert.AreEqual(1, assistant.HangUpCalls);
        Assert.AreEqual(0, ingress.Events.Count);
    }

    private static (ShellViewModel Shell, RecordingIngress Ingress, FakeAssistant Assistant) Create(
        AppStateMachine machine,
        bool? isActive)
    {
        var ingress = new RecordingIngress();
        var directory = Path.Combine(Path.GetTempPath(), "sayinput-sleep-tests", Guid.NewGuid().ToString("N"));
        var settings = new JsonAppSettings(
            Path.Combine(directory, "config.json"), migrators: [], NullLogger<JsonAppSettings>.Instance);
        var settingsViewModel = new SettingsViewModel(
            settings,
            new NoopSource(),
            new NoopHotkey(),
            new NoopAutostart(),
            new NoopProbe(),
            settings.Current.Asr,
            host: null,
            new NoopTerms());
        var assistant = isActive is null ? null : new FakeAssistant { IsActive = isActive.Value };
        var shell = new ShellViewModel(
            machine,
            new EmptyBuffer(),
            ingress,
            new NoopClipboard(),
            settings,
            settingsViewModel,
            Path.Combine(directory, "history"),
            assistant);
        return (shell, ingress, assistant!);
    }

    private static AppStateMachine Reach(AppState state)
    {
        var machine = new AppStateMachine();
        machine.Transition(new RuntimeCheckPassedEvent());
        if (state == AppState.Sleeping)
        {
            return machine;
        }

        machine.Transition(new PttPressedEvent());
        machine.Transition(new WarmupCompletedEvent(1, 10));
        Assert.AreEqual(state, machine.Current.Status);
        return machine;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }
    }

    private sealed class FakeAssistant : IAssistantWakeHandler
    {
        public bool IsActive { get; init; }

        public bool ThrowOnHangUp { get; set; }

        public int HangUpCalls { get; private set; }

        public bool IsEnabled => true;

        public Task<AssistantStartResult> TryStartAsync(CancellationToken ct) => Task.FromResult(AssistantStartResult.Started);

        public Task<bool> PreemptForPttAsync(bool allowFallback, CancellationToken ct) => Task.FromResult(true);

        public Task HangUpAsync()
        {
            HangUpCalls++;
            return ThrowOnHangUp ? Task.FromException(new InvalidOperationException("boom")) : Task.CompletedTask;
        }
    }

    private sealed class RecordingIngress : IPipelineEventIngress
    {
        public List<PipelineEvent> Events { get; } = [];

        public bool TryPost(PipelineEvent pipelineEvent)
        {
            Events.Add(pipelineEvent);
            return true;
        }
    }

    private sealed class EmptyBuffer : ITextBufferService
    {
        public void Add(string text)
        {
        }

        public Task<PolishAttempt> PolishAsync(PolishMode mode, CancellationToken ct) =>
            Task.FromResult<PolishAttempt>(null!);

        public string GetFinalText() => string.Empty;

        public Task<FlushResult> FlushAsync(bool enterAfterwards, CancellationToken ct) =>
            Task.FromResult<FlushResult>(null!);

        public UndoResult? Undo() => null;

        public bool DeleteLastCharacter() => false;

        public void Clear()
        {
        }

        public void ReplaceAll(string text)
        {
        }

        public IDisposable BeginEdit() => new NoopDisposable();

        public PanelSnapshot Snapshot() => new();

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class NoopClipboard : IClipboardService
    {
        public Task<ClipboardSnapshot> CaptureAsync(CancellationToken ct) => Task.FromResult<ClipboardSnapshot>(null!);

        public Task<ClipboardWriteResult> SetTextAsync(string text, CancellationToken ct) =>
            Task.FromResult<ClipboardWriteResult>(null!);

        public Task<ClipboardRestoreResult> TryRestoreAsync(ClipboardSnapshot snapshot, ClipboardWriteReceipt receipt, CancellationToken ct) =>
            Task.FromResult<ClipboardRestoreResult>(null!);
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
        public Task<StaticTermDocument> ReadAsync(CancellationToken ct) => Task.FromResult(new StaticTermDocument());

        public Task<StaticTermWriteResult> SaveAsync(string editorText, CancellationToken ct) => Task.FromResult(new StaticTermWriteResult());
    }
}
