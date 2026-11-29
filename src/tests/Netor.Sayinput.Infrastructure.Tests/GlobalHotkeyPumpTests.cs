using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Input;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class GlobalHotkeyPumpTests
{
    [TestMethod]
    public async Task Chord_PostsPressAndRelease()
    {
        var ingress = new RecordingIngress();
        var source = new ScriptedKeyEdgeSource();
        var settings = new MemorySettings(new AppOptions());
        using var pump = new GlobalHotkeyPump(settings, ingress, SilentLog.Instance, source);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var run = pump.RunAsync(cancel.Token);
        var at = new DateTimeOffset(2026, 11, 28, 1, 0, 0, TimeSpan.Zero);
        source.Push(new KeyEdge("left windows", true, at));
        source.Push(new KeyEdge("left alt", true, at.AddMilliseconds(15)));
        source.Push(new KeyEdge("left alt", false, at.AddMilliseconds(400)));
        await WaitForAsync(ingress, 2);
        cancel.Cancel();
        await run;

        Assert.IsInstanceOfType<PttPressedEvent>(ingress.Events[0]);
        var released = (PttReleasedEvent)ingress.Events[1];
        Assert.AreEqual(0.385, released.HeldSeconds, 0.001);
    }

    [TestMethod]
    public async Task VoiceWake_DoesNotPostPtt()
    {
        var ingress = new RecordingIngress();
        var source = new ScriptedKeyEdgeSource();
        var settings = new MemorySettings(new AppOptions { InputMode = InputMode.VoiceWake });
        using var pump = new GlobalHotkeyPump(settings, ingress, SilentLog.Instance, source);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var run = pump.RunAsync(cancel.Token);
        var at = DateTimeOffset.UtcNow;
        source.Push(new KeyEdge("left windows", true, at));
        source.Push(new KeyEdge("left alt", true, at));
        await WaitForAsync(ingress, 1);
        cancel.Cancel();
        await run;

        var warning = (WarningRaisedEvent)ingress.Events[0];
        Assert.AreEqual("当前是唤醒态，按住说话快捷键不接管", warning.Text);
        Assert.IsFalse(ingress.Events.OfType<PttPressedEvent>().Any());
    }

    [TestMethod]
    public async Task PermissionDenied_PostsReasonWithoutThrowing()
    {
        var ingress = new RecordingIngress();
        var settings = new MemorySettings(new AppOptions());
        using var pump = new GlobalHotkeyPump(settings, ingress, SilentLog.Instance, new DeniedKeyEdgeSource());
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await pump.RunAsync(cancel.Token);

        Assert.AreEqual(HotkeyAvailability.PermissionDenied, pump.Availability);
        var warning = (WarningRaisedEvent)ingress.Events[0];
        Assert.AreEqual("需要辅助功能权限才能监听全局热键", warning.Text);
    }

    [TestMethod]
    public async Task SettingsChange_UsesNewChord()
    {
        var ingress = new RecordingIngress();
        var source = new ScriptedKeyEdgeSource();
        var settings = new MemorySettings(new AppOptions());
        using var pump = new GlobalHotkeyPump(settings, ingress, SilentLog.Instance, source);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var run = pump.RunAsync(cancel.Token);
        settings.Update(new AppOptions { Ptt = new PttOptions { Keys = ["a"] } });
        await Task.Delay(120);
        source.Push(new KeyEdge("a", true, DateTimeOffset.UtcNow));
        await WaitForAsync(ingress, 1);
        cancel.Cancel();
        await run;

        Assert.IsInstanceOfType<PttPressedEvent>(ingress.Events[0]);
    }

    [TestMethod]
    public void Queue_DropsNewestWhenFull()
    {
        var queue = new KeyEdgeQueue();
        var at = DateTimeOffset.UtcNow;
        for (var i = 0; i < 256; i++)
        {
            Assert.IsTrue(queue.TryWrite(new KeyEdge("a", true, at)));
        }

        Assert.IsFalse(queue.TryWrite(new KeyEdge("b", true, at)));
        Assert.AreEqual(1, queue.Dropped);
        Assert.IsTrue(queue.TryRead(out var first));
        Assert.AreEqual("a", first.Key);
    }

    [TestMethod]
    public void LinuxSession_WaylandUsesPortal()
    {
        var source = LinuxKeySource.Create("wayland", ":0");

        Assert.IsInstanceOfType<WaylandPortalKeySource>(source);
        Assert.AreEqual(HotkeyAvailability.Unknown, source.Availability);
        Assert.IsTrue(source.CanOpenPermissionSettings);
        source.Dispose();
    }

    [TestMethod]
    public async Task MissedKeyUp_PostsRelease()
    {
        var ingress = new RecordingIngress();
        var source = new ScriptedKeyEdgeSource { Probe = key => key == "left alt" ? false : true };
        var settings = new MemorySettings(new AppOptions());
        using var pump = new GlobalHotkeyPump(settings, ingress, SilentLog.Instance, source);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var run = pump.RunAsync(cancel.Token);
        var at = DateTimeOffset.UtcNow;
        source.Push(new KeyEdge("left windows", true, at));
        source.Push(new KeyEdge("left alt", true, at));
        await WaitForAsync(ingress, 2);
        cancel.Cancel();
        await run;

        Assert.IsInstanceOfType<PttPressedEvent>(ingress.Events[0]);
        Assert.IsInstanceOfType<PttReleasedEvent>(ingress.Events[1]);
        Assert.IsFalse(ingress.Events.OfType<WarningRaisedEvent>().Any(item => item.Text.Contains("卡死", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ForceEnd_DropsTheLaterKeyUp()
    {
        var ingress = new RecordingIngress();
        var source = new ScriptedKeyEdgeSource { Probe = _ => true };
        var settings = new MemorySettings(new AppOptions());
        using var pump = new GlobalHotkeyPump(settings, ingress, SilentLog.Instance, source);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var run = pump.RunAsync(cancel.Token);
        var at = DateTimeOffset.UtcNow.AddSeconds(-121);
        source.Push(new KeyEdge("left windows", true, at));
        source.Push(new KeyEdge("left alt", true, at));
        await WaitForAsync(ingress, 1);
        await Task.Delay(800);
        source.Push(new KeyEdge("left alt", false, DateTimeOffset.UtcNow));
        await Task.Delay(200);
        cancel.Cancel();
        await run;

        Assert.AreEqual(1, ingress.Events.Count);
        Assert.IsInstanceOfType<PttPressedEvent>(ingress.Events[0]);
    }


    [TestMethod]
    public void KeyMaps_DefaultChord()
    {
        Assert.AreEqual("left windows", WindowsKeyMap.ToCanonical(0x5B));
        Assert.AreEqual("left alt", WindowsKeyMap.ToCanonical(0xA4));
        Assert.AreEqual("a", WindowsKeyMap.ToCanonical(0x41));
        Assert.AreEqual("left windows", MacKeyMap.ToCanonical(0x37));
        Assert.AreEqual("left alt", MacKeyMap.ToCanonical(0x3A));
        Assert.IsTrue(MacKeyMap.IsDown(0x3A, 0x0020));
        Assert.AreEqual("left alt", X11KeyMap.ToCanonical(0xFFE9));
        Assert.AreEqual("left windows", X11KeyMap.ToCanonical(0xFFEB));
        Assert.AreEqual("f1", X11KeyMap.ToCanonical(0xFFBE));
    }

    [TestMethod]
    public async Task Capture_DoesNotPostPtt()
    {
        var ingress = new RecordingIngress();
        var source = new ScriptedKeyEdgeSource();
        var settings = new MemorySettings(new AppOptions());
        using var pump = new GlobalHotkeyPump(settings, ingress, SilentLog.Instance, source);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var run = pump.RunAsync(cancel.Token);
        string[]? captured = null;
        pump.ChordCaptured += (_, args) => captured = args.Keys.ToArray();
        pump.ArmChordCapture();
        await Task.Delay(40);
        var at = DateTimeOffset.UtcNow;
        source.Push(new KeyEdge("c", true, at));
        source.Push(new KeyEdge("c", false, at));
        var until = DateTime.UtcNow.AddSeconds(1);
        while (captured is null && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        cancel.Cancel();
        await run;
        Assert.IsNotNull(captured);
        Assert.AreEqual("c", captured[0]);
        Assert.IsFalse(ingress.Events.OfType<PttPressedEvent>().Any());
    }

    [TestMethod]
    public async Task Poll_PressesWhenHookIsSilent()
    {
        var down = new Dictionary<string, bool>(StringComparer.Ordinal);
        var ingress = new RecordingIngress();
        var source = new ScriptedKeyEdgeSource { Probe = key => down.TryGetValue(key, out var value) && value };
        var settings = new MemorySettings(new AppOptions());
        using var pump = new GlobalHotkeyPump(settings, ingress, SilentLog.Instance, source);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var run = pump.RunAsync(cancel.Token);
        await Task.Delay(80);
        down["left windows"] = true;
        down["left alt"] = true;
        await WaitForAsync(ingress, 1);
        cancel.Cancel();
        await run;
        Assert.IsInstanceOfType<PttPressedEvent>(ingress.Events[0]);
    }

    [TestMethod]
    public async Task SpuriousUp_IgnoredWhileKeyStillDown()
    {
        var ingress = new RecordingIngress();
        var source = new ScriptedKeyEdgeSource { Probe = _ => true };
        var settings = new MemorySettings(new AppOptions());
        using var pump = new GlobalHotkeyPump(settings, ingress, SilentLog.Instance, source);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var run = pump.RunAsync(cancel.Token);
        var at = DateTimeOffset.UtcNow;
        source.Push(new KeyEdge("left windows", true, at));
        source.Push(new KeyEdge("left alt", true, at));
        await WaitForAsync(ingress, 1);
        source.Push(new KeyEdge("left alt", false, at.AddMilliseconds(20)));
        await Task.Delay(250);
        Assert.AreEqual(1, ingress.Events.Count);
        Assert.IsInstanceOfType<PttPressedEvent>(ingress.Events[0]);
        cancel.Cancel();
        await run;

    }

    [TestMethod]
    public async Task PollBlip_DoesNotRelease()
    {
        var down = new Dictionary<string, bool>(StringComparer.Ordinal);
        var ingress = new RecordingIngress();
        var source = new ScriptedKeyEdgeSource { Probe = key => down.TryGetValue(key, out var value) && value };
        var settings = new MemorySettings(new AppOptions());
        using var pump = new GlobalHotkeyPump(settings, ingress, SilentLog.Instance, source);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var run = pump.RunAsync(cancel.Token);
        await Task.Delay(80);
        down["left windows"] = true;
        down["left alt"] = true;
        await WaitForAsync(ingress, 1);
        down["left alt"] = false;
        await Task.Delay(30);
        down["left alt"] = true;
        await Task.Delay(180);
        Assert.AreEqual(1, ingress.Events.Count);
        Assert.IsInstanceOfType<PttPressedEvent>(ingress.Events[0]);
        cancel.Cancel();
        await run;

    }



    private static async Task WaitForAsync(RecordingIngress ingress, int count)
    {
        var until = DateTime.UtcNow.AddSeconds(1);
        while (ingress.Events.Count < count && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        Assert.IsTrue(ingress.Events.Count >= count, "热键事件没有在 1 秒内到达");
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

    private sealed class MemorySettings(AppOptions current) : IAppSettings
    {
        public AppOptions Current { get; private set; } = current;

        public event EventHandler<AppOptions>? Changed;

        public void Update(AppOptions options)
        {
            Current = options;
            Changed?.Invoke(this, options);
        }

        public Task SaveAsync(AppOptions options, CancellationToken ct)
        {
            Update(options);
            return Task.CompletedTask;
        }

        public AppOptions Reload() => Current;
    }

    private sealed class ScriptedKeyEdgeSource : KeyEdgeSourceBase
    {
        public Func<string, bool?>? Probe { get; init; }

        public void Push(KeyEdge edge) => Publish(edge);

        public override bool? IsKeyDown(string canonicalKey) => Probe?.Invoke(canonicalKey);

        public override void Start() => Availability = HotkeyAvailability.Ready;

        public override void Dispose()
        {
        }
    }

    private sealed class DeniedKeyEdgeSource : KeyEdgeSourceBase
    {
        public DeniedKeyEdgeSource()
        {
            Availability = HotkeyAvailability.PermissionDenied;
            UnavailableReason = "需要辅助功能权限才能监听全局热键";
        }

        public override void Start()
        {
        }

        public override void Dispose()
        {
        }
    }

    private sealed class SilentLog : ILogger
    {
        public static readonly SilentLog Instance = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => false;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
        }
    }
}
