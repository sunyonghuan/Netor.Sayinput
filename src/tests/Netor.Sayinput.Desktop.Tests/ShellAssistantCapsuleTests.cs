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
/// 助手模式下胶囊状态的接线回归（「助手模式唤醒后胶囊不切换」缺陷）。
/// <para>
/// 根因：<see cref="ShellViewModel.Tick"/> 只读主状态机，而助手通话由独立状态机管理、主状态全程停在
/// <c>Sleeping</c>；<c>PanelVisibility.IsAwake</c> 又要求状态为 Listening，胶囊因此永远等不到通话态。
/// 这里锁住三件事：通话开始 / 结束时属性确实翻转、<see cref="ShellViewModel.IsVoiceAwake"/> 跟着翻转、
/// 变化通知确实发出（只改属性不通知，绑定到界面的胶囊照样不动）。
/// </para>
/// </summary>
[TestClass]
public sealed partial class ShellAssistantCapsuleTests
{
    [TestMethod]
    public void 助手通话开始_主状态休眠时胶囊唤醒并发出通知()
    {
        var (shell, assistant) = Create();
        shell.Tick();
        Assert.IsFalse(shell.IsVoiceAwake, "通话前不应视为已唤醒");

        var awakened = 0;
        var assistantChanged = 0;
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.IsVoiceAwake)) awakened++;
            if (e.PropertyName == nameof(ShellViewModel.IsAssistantCallActive)) assistantChanged++;
        };

        assistant.IsActive = true;
        shell.Tick();

        Assert.AreEqual(AppState.Sleeping, shell.Status, "主状态机应保持 Sleeping，这是本缺陷的前提");
        Assert.IsTrue(shell.IsAssistantCallActive);
        Assert.IsTrue(shell.IsVoiceAwake, "助手通话中胶囊必须切到聆听形态");
        Assert.AreEqual(1, assistantChanged, "IsAssistantCallActive 变化必须通知一次");
        Assert.AreEqual(1, awakened, "IsVoiceAwake 变化必须通知一次");
    }

    [TestMethod]
    public void 助手通话结束_胶囊回到待机()
    {
        var (shell, assistant) = Create(isActive: true);
        shell.Tick();
        Assert.IsTrue(shell.IsVoiceAwake);

        var slept = 0;
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.IsVoiceAwake)) slept++;
        };

        assistant.IsActive = false;
        shell.Tick();

        Assert.IsFalse(shell.IsAssistantCallActive);
        Assert.IsFalse(shell.IsVoiceAwake, "挂断后主状态机仍是 Sleeping，胶囊必须回到待机");
        Assert.AreEqual(1, slept);
    }

    [TestMethod]
    public void 通话状态不变时不重复通知()
    {
        var (shell, assistant) = Create();
        assistant.IsActive = true;
        shell.Tick();

        var changes = 0;
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.IsAssistantCallActive)) changes++;
        };

        shell.Tick();
        shell.Tick();

        Assert.AreEqual(0, changes, "每个 Tick 都广播会让界面无谓重绘");
    }

    [TestMethod]
    public void 未注入助理时属性恒为假()
    {
        var (shell, _) = Create(injectAssistant: false);
        shell.Tick();

        Assert.IsFalse(shell.IsAssistantCallActive);
        Assert.IsFalse(shell.IsVoiceAwake);
    }

    private static (ShellViewModel Shell, FakeAssistant Assistant) Create(
        bool isActive = false,
        bool injectAssistant = true)
    {
        var machine = new AppStateMachine();
        machine.Transition(new RuntimeCheckPassedEvent());
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);

        var directory = Path.Combine(Path.GetTempPath(), "sayinput-assistant-capsule-tests", Guid.NewGuid().ToString("N"));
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
        var assistant = new FakeAssistant { IsActive = isActive };
        var shell = new ShellViewModel(
            machine,
            new EmptyBuffer(),
            new RecordingIngress(),
            new NoopClipboard(),
            settings,
            settingsViewModel,
            Path.Combine(directory, "history"),
            injectAssistant ? assistant : null);
        return (shell, assistant);
    }

    private sealed class FakeAssistant : IAssistantWakeHandler
    {
        public bool IsActive { get; set; }

        public bool IsEnabled => true;

        public Task<AssistantStartResult> TryStartAsync(CancellationToken ct) => Task.FromResult(AssistantStartResult.Started);

        public Task<bool> PreemptForPttAsync(bool allowFallback, CancellationToken ct) => Task.FromResult(true);

        public Task HangUpAsync() => Task.CompletedTask;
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
