using Netor.Sayinput.Application.Speech;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class SpeechServiceTests
{
    [TestMethod]
    public async Task Enqueue_ReturnsBeforeSynthesisFinishes()
    {
        var synth = new GateSynth { HoldFirst = true };
        await using var service = Create(synth, new GatePlayer(), new RecordingEcho());
        var started = DateTime.UtcNow;

        service.Enqueue("我来了");

        Assert.IsTrue(DateTime.UtcNow - started < TimeSpan.FromMilliseconds(200));
        synth.Release();
    }

    [TestMethod]
    public async Task PreloadedWakeCues_AreReusedOnFirstPlayback()
    {
        var synth = new GateSynth();
        await using var service = Create(synth, new GatePlayer(), new RecordingEcho());
        string[] cues = ["我来了", "我在"];
        await service.PreloadAsync(cues, CancellationToken.None);
        Assert.AreEqual(2, synth.Calls);
        foreach (var cue in cues)
            await service.SpeakAsync(cue, CancellationToken.None);
        Assert.AreEqual(2, synth.Calls);
    }

    [TestMethod]
    public async Task SameText_UsesCache()
    {
        var synth = new GateSynth();
        await using var service = Create(synth, new GatePlayer(), new RecordingEcho());

        await service.SpeakAsync("我来了", CancellationToken.None);
        await service.SpeakAsync("我来了", CancellationToken.None);

        Assert.AreEqual(1, synth.Calls);
    }

    [TestMethod]
    public async Task RateChange_MissesCache()
    {
        var synth = new GateSynth();
        var settings = new HolderSettings(new AppOptions());
        await using var service = Create(synth, new GatePlayer(), new RecordingEcho(), settings);

        await service.SpeakAsync("我来了", CancellationToken.None);
        settings.Current = settings.Current with { Speech = settings.Current.Speech with { Rate = 1.5 } };
        settings.Raise();
        await service.SpeakAsync("我来了", CancellationToken.None);

        Assert.AreEqual(2, synth.Calls);
    }

    [TestMethod]
    public async Task NaturalEnd_NotifiesEchoTail()
    {
        var echo = new RecordingEcho();
        await using var service = Create(new GateSynth(), new GatePlayer(), echo);

        await service.SpeakAsync("到点了", CancellationToken.None);

        Assert.AreEqual(1, echo.Begins);
        Assert.AreEqual(1, echo.Ends);
        Assert.AreEqual(0, echo.Cancels);
    }

    [TestMethod]
    public async Task CancelAll_StopsPlaybackWithoutTail()
    {
        var player = new GatePlayer { Hold = true };
        var echo = new RecordingEcho();
        await using var service = Create(new GateSynth(), player, echo);
        var playing = service.SpeakAsync("到点了", CancellationToken.None);
        await WaitUntil(() => echo.Begins == 1);

        service.CancelAll();
        await playing;

        Assert.IsTrue(player.StopCalls >= 1);
        Assert.AreEqual(0, echo.Ends);
        Assert.IsTrue(echo.Cancels >= 1);
    }

    [TestMethod]
    public async Task QueueFull_DropsOldestWaiting()
    {
        var synth = new GateSynth { HoldFirst = true };
        await using var service = Create(synth, new GatePlayer(), new RecordingEcho());
        service.Enqueue("hold");
        await WaitUntil(() => synth.Calls == 1);

        service.Enqueue("drop-me");
        for (var i = 0; i < 32; i++)
            service.Enqueue("keep-" + i);

        synth.Release();
        await WaitUntil(() => synth.Calls >= 33);

        var texts = synth.Snapshot();
        Assert.IsFalse(texts.Contains("drop-me"));
        Assert.IsTrue(texts.Contains("keep-31"));
    }

    [TestMethod]
    public async Task HighPriority_PlaysBeforeQueuedNormal()
    {
        var synth = new GateSynth { HoldFirst = true };
        await using var service = Create(synth, new GatePlayer(), new RecordingEcho());
        service.Enqueue("first");
        await WaitUntil(() => synth.Calls == 1);
        service.Enqueue("normal");
        service.Enqueue("high", CuePriority.High);
        synth.Release();
        await WaitUntil(() => synth.Calls >= 3);

        var texts = synth.Snapshot();
        Assert.AreEqual("high", texts[1]);
        Assert.AreEqual("normal", texts[2]);
    }

    [TestMethod]
    public async Task Disabled_DoesNotSynthesize()
    {
        var synth = new GateSynth();
        var settings = new HolderSettings(new AppOptions { Speech = new SpeechOptions { Enabled = false } });
        await using var service = Create(synth, new GatePlayer(), new RecordingEcho(), settings);

        service.Enqueue("我来了");
        await Task.Delay(50);

        Assert.AreEqual(0, synth.Calls);
    }

    [TestMethod]
    public async Task Mp3_DoesNotMute()
    {
        var synth = new GateSynth { Format = AudioFormat.Mp3 };
        var echo = new RecordingEcho();
        await using var service = Create(synth, new GatePlayer(), echo);

        await service.SpeakAsync("我来了", CancellationToken.None);

        Assert.AreEqual(0, echo.Begins);
    }

    [TestMethod]
    public void NagAnnouncer_EnqueuesHigh()
    {
        var speech = new RecordingSpeech();
        new SpeechNagAnnouncer(speech).Announce("该喝水了");

        Assert.AreEqual(CuePriority.High, speech.Items[0].Priority);
        Assert.AreEqual("该喝水了", speech.Items[0].Text);
    }

    private static SpeechService Create(
        ISpeechSynthesizer synth,
        IAudioPlayer player,
        IEchoGuard echo,
        IAppSettings? settings = null) =>
        new(synth, player, echo, settings ?? new HolderSettings(new AppOptions()));

    private static async Task WaitUntil(Func<bool> ready)
    {
        for (var i = 0; i < 100 && !ready(); i++)
            await Task.Delay(20);

        Assert.IsTrue(ready());
    }

    private static SynthesizedAudio Sample(AudioFormat format) =>
        new(new byte[] { 1, 2, 3, 4 }, format);

    private sealed class HolderSettings(AppOptions current) : IAppSettings
    {
        public AppOptions Current { get; set; } = current;

        public Task SaveAsync(AppOptions options, CancellationToken ct) => Task.CompletedTask;

        public AppOptions Reload() => Current;

        public event EventHandler<AppOptions>? Changed;

        public void Raise() => Changed?.Invoke(this, Current);
    }

    private sealed class GateSynth : ISpeechSynthesizer
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _gate = new();
        private readonly List<string> _texts = [];

        public bool HoldFirst { get; init; }

        public AudioFormat Format { get; init; } = AudioFormat.WavPcm16;

        public int Calls { get; private set; }

        public string ActiveBackend => "Fake";

        public List<string> Snapshot()
        {
            lock (_gate)
                return [.. _texts];
        }

        public async Task<SynthesizedAudio?> SynthesizeAsync(
            string text,
            SynthesisOptions options,
            CancellationToken cancellationToken)
        {
            var call = 0;
            lock (_gate)
            {
                Calls++;
                call = Calls;
                _texts.Add(text);
            }

            if (HoldFirst && call == 1)
                await _release.Task.WaitAsync(cancellationToken);

            return Sample(Format);
        }

        public void Release() => _release.TrySetResult();
    }

    private sealed class GatePlayer : IAudioPlayer
    {
        public bool Hold { get; init; }

        public int StopCalls { get; private set; }

        public bool IsPlaying => false;

        public Task PlayAsync(SynthesizedAudio audio, CancellationToken cancellationToken) =>
            Hold ? Task.Delay(Timeout.Infinite, cancellationToken) : Task.CompletedTask;

        public void StopAll() => StopCalls++;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingEcho : IEchoGuard
    {
        public int Begins;
        public int Ends;
        public int Cancels;

        public bool IsMuted => Begins > Ends + Cancels;

        public event EventHandler<bool>? MuteChanged { add { } remove { } }

        public void BeginPlayback() => Interlocked.Increment(ref Begins);

        public void EndPlayback(DateTimeOffset endedAt) => Interlocked.Increment(ref Ends);

        public void CancelPlayback() => Interlocked.Increment(ref Cancels);

        public bool IsMutedAt(DateTimeOffset instant) => IsMuted;
    }

    private sealed class RecordingSpeech : ISpeechService
    {
        public List<(string Text, CuePriority Priority)> Items { get; } = [];

        public bool IsEnabled { get; set; } = true;

        public void Enqueue(string text, CuePriority priority = CuePriority.Normal) =>
            Items.Add((text, priority));

        public Task SpeakAsync(string text, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<PreviewResult> PreviewAsync(string text, SynthesisOptions options, CancellationToken cancellationToken) =>
            Task.FromResult(PreviewResult.Silent);

        public Task PreloadAsync(IEnumerable<string> texts, CancellationToken cancellationToken) => Task.CompletedTask;

        public void CancelAll()
        {
        }
    }
}
