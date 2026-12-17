using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.Reminders;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Netor.Sayinput.Application.Tests;

/// <summary>
/// 助理模式闭环修正 E：助理模式启动时不预热听写供应商。
/// 判定点在 PipelineEffectExecutor 收到 StartWarmupEffect 时；用真实 WarmupCoordinator + 计数假引擎验证。
/// </summary>
[TestClass]
public sealed class PipelineEffectExecutorWarmupTests
{
    [TestMethod]
    public async Task WarmupRequested_AssistantVoiceWake_SkipsDictationWarmupAndReturnsToSleeping()
    {
        // WarmupRequestedEvent 只在 Sleeping 被接受，先过运行时检查。
        var machine = ReadyMachine();
        var channel = new PipelineChannel();
        var asr = new CountingAsr();
        var speech = new RecordingSpeech();
        var executor = CreateExecutor(channel, machine, asr, speech,
            new AppOptions { InputMode = InputMode.VoiceWake, Assistant = new AssistantOptions { Enabled = true } });

        Drive(machine, new WarmupRequestedEvent(), executor);

        // executor 投递 WarmupSkippedEvent；这里模拟宿主循环消化它，验证状态机完整转移。
        Assert.IsTrue(channel.Reader.TryRead(out var skipped), "跳过时应投递 WarmupSkippedEvent");
        Assert.IsInstanceOfType<WarmupSkippedEvent>(skipped);
        var afterSkip = machine.Transition(skipped);
        Assert.IsTrue(afterSkip.Accepted);
        Assert.AreEqual(AppState.Sleeping, afterSkip.Next);

        Assert.AreEqual(0, asr.WarmupCalls, "助理模式启动不应预热听写引擎");
        Assert.AreEqual(0, speech.Cues.Count, "跳过预热不应播报「模型加载完成」");
        Assert.IsFalse(channel.Reader.TryRead(out _), "跳过预热不应投递 WarmupFailed / WarmupCompleted");
        Assert.IsFalse(machine.Current.IsModelLoaded, "跳过预热不得谎报模型已加载");

        // PTT 首按仍走正常预热（IsModelLoaded=false → Warming），对应 allowDictationFallback 场景。
        var pressed = machine.Transition(new PttPressedEvent());
        Assert.AreEqual(AppState.Warming, pressed.Next, "PTT 首按应进入 Warming 现场预热");
        await executor.ExecuteAsync(new PttPressedEvent(), pressed, CancellationToken.None);
        Assert.AreEqual(1, asr.WarmupCalls, "PTT 首按应触发听写预热");
        Assert.IsTrue(Drain(channel).OfType<WarmupCompletedEvent>().Any());
    }

    [TestMethod]
    public async Task WarmupRequested_AssistantDisabled_WarmsUpAsBefore()
    {
        // WarmupRequestedEvent 只在 Sleeping 被接受，先过运行时检查。
        var machine = ReadyMachine();
        var channel = new PipelineChannel();
        var asr = new CountingAsr();
        var speech = new RecordingSpeech();
        var executor = CreateExecutor(channel, machine, asr, speech,
            new AppOptions { InputMode = InputMode.VoiceWake, Assistant = new AssistantOptions { Enabled = false } });

        await DriveAsync(machine, channel, new WarmupRequestedEvent(), executor);

        Assert.AreEqual(1, asr.WarmupCalls);
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
        Assert.IsTrue(machine.Current.IsModelLoaded);
        Assert.AreEqual(1, speech.Cues.Count, "非助理模式保留「模型加载完成」播报");
    }

    [TestMethod]
    public async Task WarmupRequested_AssistantEnabledPushToTalk_WarmsUpAsBefore()
    {
        // WarmupRequestedEvent 只在 Sleeping 被接受，先过运行时检查。
        var machine = ReadyMachine();
        var channel = new PipelineChannel();
        var asr = new CountingAsr();
        var speech = new RecordingSpeech();
        var executor = CreateExecutor(channel, machine, asr, speech,
            new AppOptions { InputMode = InputMode.PushToTalk, Assistant = new AssistantOptions { Enabled = true } });

        await DriveAsync(machine, channel, new WarmupRequestedEvent(), executor);

        Assert.AreEqual(1, asr.WarmupCalls);
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
        Assert.IsTrue(machine.Current.IsModelLoaded);
        Assert.AreEqual(1, speech.Cues.Count);
    }

    [TestMethod]
    public void WarmupSkipped_WarmingOnly_TransitionsToSleepingWithoutEffects()
    {
        var machine = new AppStateMachine();
        machine.Transition(new RuntimeCheckPassedEvent());
        machine.Transition(new WarmupRequestedEvent());

        var result = machine.Transition(new WarmupSkippedEvent(3));

        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Sleeping, result.Next);
        // 跳过听写预热仍要播报就绪提示（用户靠它判断可以喊唤醒词了）。
        Assert.AreEqual(1, result.Effects.Count);
        Assert.IsInstanceOfType(result.Effects[0], typeof(SpeakEffect));
        Assert.IsFalse(machine.Current.IsModelLoaded);
    }

    private static AppStateMachine ReadyMachine()
    {
        var machine = new AppStateMachine();
        machine.Transition(new RuntimeCheckPassedEvent());
        return machine;
    }

    private static void Drive(AppStateMachine machine, PipelineEvent source, PipelineEffectExecutor executor)
    {
        var result = machine.Transition(source);
        Assert.IsTrue(result.Accepted);
        executor.ExecuteAsync(source, result, CancellationToken.None).GetAwaiter().GetResult();
    }

    /// <summary>走完整的「转移 → 执行效果 → 消化回投事件（Completed / Speak）」循环。</summary>
    private static async Task DriveAsync(
        AppStateMachine machine, PipelineChannel channel, PipelineEvent source, PipelineEffectExecutor executor)
    {
        var result = machine.Transition(source);
        Assert.IsTrue(result.Accepted);
        await executor.ExecuteAsync(source, result, CancellationToken.None);

        while (channel.Reader.TryRead(out var posted))
        {
            var next = machine.Transition(posted);
            if (next.Accepted)
                await executor.ExecuteAsync(posted, next, CancellationToken.None);
        }
    }

    private static List<PipelineEvent> Drain(PipelineChannel channel)
    {
        var events = new List<PipelineEvent>();
        while (channel.Reader.TryRead(out var evt))
            events.Add(evt);
        return events;
    }

    private static PipelineEffectExecutor CreateExecutor(
        PipelineChannel channel, AppStateMachine machine, IAsrEngine asr, ISpeechService speech, AppOptions options)
    {
        var nag = new NagCoordinator(new FakeReminders(), channel, machine);
        return new PipelineEffectExecutor(
            options, machine, channel, new NoopCapture(), asr, null!, null!, new WarmupCoordinator(asr),
            null!, null!, null!, new DeferredSegmentQueue(), new NoopPtt(), new NoopWake(), null!, nag, speech);
    }

    private sealed class NoopPtt : IPttSessionOrchestrator
    {
        public bool IsActive { get; private set; }

        public bool TryStart()
        {
            IsActive = true;
            return true;
        }

        public Task StopAsync(CancellationToken ct)
        {
            IsActive = false;
            return Task.CompletedTask;
        }

        public Task OnExternalReleaseAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NoopWake : IWakeActivator
    {
        public Task PrepareAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NoopCapture : IAudioCapture
    {
        public bool IsRunning => true;

        public bool PttGate { get; set; }

        public bool KeywordSpottingEnabled { get; set; }

        public bool ContinuousUplinkEnabled { get; set; }

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public IReadOnlyList<AudioDevice> EnumerateDevices() => [];

        public Task SwitchDeviceAsync(string? deviceId, CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CountingAsr : IAsrEngine
    {
        private EngineState _state = EngineState.Unloaded;

        public int WarmupCalls { get; private set; }

        public EngineState State => _state;

        public Task WarmupAsync(CancellationToken ct)
        {
            WarmupCalls++;
            _state = EngineState.Ready;
            return Task.CompletedTask;
        }

        public Task<TranscriptionResult> TranscribeAsync(ReadOnlyMemory<float> samples, string biasContext, CancellationToken ct)
            => throw new NotSupportedException();

        public Task UnloadAsync(CancellationToken ct)
        {
            _state = EngineState.Unloaded;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingSpeech : ISpeechService
    {
        public List<string> Cues { get; } = [];

        public bool IsEnabled { get; set; } = true;

        public void Enqueue(string text, CuePriority priority = CuePriority.Normal) => Cues.Add(text);

        public Task<PreviewResult> PreviewAsync(string text, SynthesisOptions options, CancellationToken ct)
            => Task.FromResult(PreviewResult.Silent);

        public Task SpeakAsync(string text, CancellationToken ct) => Task.CompletedTask;

        public Task PreloadAsync(IEnumerable<string> texts, CancellationToken ct) => Task.CompletedTask;

        public void CancelAll()
        {
        }
    }

    private sealed class FakeReminders : IReminderService
    {
        public IReadOnlyList<Reminder> All => [];

        public event EventHandler<Reminder>? Due2
        {
            add { }
            remove { }
        }

        public Task AddAsync(Reminder reminder, CancellationToken ct) => Task.CompletedTask;

        public Task RemoveAsync(Guid id, CancellationToken ct) => Task.CompletedTask;

        public Task UpdateAsync(Reminder reminder, CancellationToken ct) => Task.CompletedTask;

        public Task<ReminderTurnResult> ParseTurnAsync(string text, IReadOnlyList<ChatMessage> history, CancellationToken ct)
            => throw new NotSupportedException();

        public IReadOnlyList<Reminder> Due(DateTimeOffset now) => [];

        public Task CheckDueAsync(DateTimeOffset now, CancellationToken ct) => Task.CompletedTask;
    }
}
