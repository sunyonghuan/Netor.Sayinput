using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.Realtime;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;
namespace Netor.Sayinput.Application.Tests;

/// <summary>
/// B12：唤醒词分流。助理开启且接管成功时，唤醒词不进听写状态机、不预热；
/// 助理关闭时保持原路径（Sleeping → Warming）。
/// </summary>
[TestClass]
public sealed class PipelineHostedServiceAssistantTests
{
    private static PipelineHostedService CreateService(
        PipelineChannel pipeline, AppStateMachine machine, RecordingSink sink, FakeAssistantWakeHandler fake,
        ISpeechService? speech = null)
        // 参数顺序：channel, machine, sink, executor, deferred, options, sessions, logger, streaming, assistant, speech
        => new(pipeline, machine, sink, null, null, null, null, null, null, fake, speech);

    private static WakeWordDetectedEvent WakeWord() => new("小月", true);

    [TestMethod]
    public async Task RunAsync_AssistantDisabled_WakeWordEntersWarmup()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var fake = new FakeAssistantWakeHandler { IsEnabled = false };
        var service = CreateService(pipeline, machine, sink, fake);

        await pipeline.WriteAsync(WakeWord());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.AreEqual(AppState.Warming, machine.Current.Status);
        Assert.AreEqual(0, fake.TryStartCalls);
    }

    [TestMethod]
    public async Task RunAsync_AssistantEnabled_WakeWordBypassesStateMachine()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = AssistantStartResult.Started };
        var service = CreateService(pipeline, machine, sink, fake);

        await pipeline.WriteAsync(WakeWord());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
        Assert.AreEqual(1, fake.TryStartCalls);
        Assert.HasCount(0, sink.Accepted);
    }

    [TestMethod]
    public async Task RunAsync_AssistantActive_RepeatedWakeWordCallsStartEachTime()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, IsActive = true, TryStartResult = AssistantStartResult.Started };
        var service = CreateService(pipeline, machine, sink, fake);

        await pipeline.WriteAsync(WakeWord());
        await pipeline.WriteAsync(WakeWord());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        // 接口层每次唤醒都调用 TryStartAsync；「已活跃不重复启动」的幂等由 AssistantWakeHandler 实现保证。
        Assert.AreEqual(2, fake.TryStartCalls);
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
        Assert.HasCount(0, sink.Accepted);
    }

    [TestMethod]
    public async Task RunAsync_AssistantStartFailed_WakeWordDoesNotEnterStateMachine()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var failed = new AssistantStartResult(
            AssistantStartOutcome.ConnectFailed, AssistantSpeechText.ConnectFailed);
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = failed };
        var service = CreateService(pipeline, machine, sink, fake);

        await pipeline.WriteAsync(WakeWord());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        // 失败即停止：不回落听写，状态保持 Sleeping，状态机既不 Accepted 也不 Ignored。
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
        Assert.AreEqual(1, fake.TryStartCalls);
        Assert.HasCount(0, sink.Accepted);
        Assert.HasCount(0, sink.Ignored);
    }

    [TestMethod]
    public async Task RunAsync_AssistantStartFailed_AnnouncesReasonWithHighPriority()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var speech = new RecordingSpeech();
        var failed = new AssistantStartResult(
            AssistantStartOutcome.NoRealtimeProvider, AssistantSpeechText.NoRealtimeProvider);
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = failed };
        var service = CreateService(pipeline, machine, sink, fake, speech);

        await pipeline.WriteAsync(new AssistantModeRequestedEvent());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.HasCount(1, speech.Cues);
        Assert.AreEqual(AssistantSpeechText.FailureAnnouncement(failed), speech.Cues[0]);
        Assert.AreEqual(CuePriority.High, speech.Priorities[0]);
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
    }

    [TestMethod]
    public async Task RunAsync_AssistantStartFailed_SpeechDisabled_NoAnnouncement()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var speech = new RecordingSpeech { IsEnabled = false };
        var failed = new AssistantStartResult(AssistantStartOutcome.UplinkFailed, AssistantSpeechText.UplinkFailed);
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = failed };
        var service = CreateService(pipeline, machine, sink, fake, speech);

        await pipeline.WriteAsync(WakeWord());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.HasCount(0, speech.Cues);
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
    }

    [TestMethod]
    public async Task RunAsync_AssistantModeCommand_StartsAssistantAndSkipsStateMachine()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = AssistantStartResult.Started };
        var service = CreateService(pipeline, machine, sink, fake);

        await pipeline.WriteAsync(new AssistantModeRequestedEvent());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.AreEqual(1, fake.TryStartCalls);
        Assert.HasCount(0, sink.Accepted);
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
    }

    [TestMethod]
    public async Task RunAsync_AssistantModeCommand_AssistantDisabled_FallsThroughAndIsIgnored()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var fake = new FakeAssistantWakeHandler { IsEnabled = false };
        var service = CreateService(pipeline, machine, sink, fake);

        await pipeline.WriteAsync(new AssistantModeRequestedEvent());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.AreEqual(0, fake.TryStartCalls);
        Assert.HasCount(1, sink.Ignored);
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
    }

    [TestMethod]
    public async Task RunAsync_AssistantStarted_AnnouncesWakeCueWithNormalPriority()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var speech = new RecordingSpeech();
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = AssistantStartResult.Started };
        var service = CreateService(pipeline, machine, sink, fake, speech);

        await pipeline.WriteAsync(WakeWord());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        // 唤醒成功必须有可听确认：文案取自 HotWakeCues，优先级 Normal（与失败播报的 High 区分）。
        Assert.HasCount(1, speech.Cues);
        Assert.IsTrue(AppStateMachine.HotWakeCues.Contains(speech.Cues[0]), $"Actual: {speech.Cues[0]}");
        Assert.AreEqual(CuePriority.Normal, speech.Priorities[0]);
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
        Assert.HasCount(0, sink.Accepted);
    }

    [TestMethod]
    public async Task RunAsync_AssistantStarted_RepeatedWake_AnnouncesCuesInRotation()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var speech = new RecordingSpeech();
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = AssistantStartResult.Started };
        var service = CreateService(pipeline, machine, sink, fake, speech);

        await pipeline.WriteAsync(WakeWord());
        await pipeline.WriteAsync(WakeWord());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        // 连续两次唤醒成功应轮换取词，不得重复同一句。
        Assert.HasCount(2, speech.Cues);
        Assert.AreNotEqual(speech.Cues[0], speech.Cues[1]);
        CollectionAssert.AllItemsAreUnique(speech.Cues);
        Assert.IsTrue(AppStateMachine.HotWakeCues.Contains(speech.Cues[1]));
        Assert.IsTrue(speech.Priorities.All(p => p == CuePriority.Normal));
    }

    [TestMethod]
    public async Task RunAsync_AssistantStarted_SpeechDisabled_NoAnnouncement()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var speech = new RecordingSpeech { IsEnabled = false };
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = AssistantStartResult.Started };
        var service = CreateService(pipeline, machine, sink, fake, speech);

        await pipeline.WriteAsync(WakeWord());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        // 播报总开关关闭时不出声，与 ReportAssistantStartFailure 的门控保持一致。
        Assert.HasCount(0, speech.Cues);
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
    }

    [TestMethod]
    public async Task RunAsync_AssistantStartFailed_DoesNotAnnounceWakeCue()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var speech = new RecordingSpeech();
        var failed = new AssistantStartResult(
            AssistantStartOutcome.ConnectFailed, AssistantSpeechText.ConnectFailed);
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = failed };
        var service = CreateService(pipeline, machine, sink, fake, speech);

        await pipeline.WriteAsync(WakeWord());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        // 失败路径行为不变：只有一条失败播报，不得再混入唤醒确认词。
        Assert.HasCount(1, speech.Cues);
        Assert.AreEqual(AssistantSpeechText.FailureAnnouncement(failed), speech.Cues[0]);
        Assert.AreEqual(CuePriority.High, speech.Priorities[0]);
        Assert.IsFalse(AppStateMachine.HotWakeCues.Contains(speech.Cues[0]));
    }

    [TestMethod]
    public async Task RunAsync_AssistantStarted_SpeechAbsent_NoException()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = AssistantStartResult.Started };
        var service = CreateService(pipeline, machine, sink, fake);

        await pipeline.WriteAsync(WakeWord());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        // 未注入 ISpeechService（speech=null）时不得抛异常，唤醒仍然成功接管。
        Assert.AreEqual(1, fake.TryStartCalls);
        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
        Assert.HasCount(0, sink.Accepted);
    }
    private sealed class FakeAssistantWakeHandler : IAssistantWakeHandler
    {
        public bool IsEnabled { get; init; }

        public bool IsActive { get; init; }

        /// <summary>TryStartAsync 的返回值；默认成功，失败用例显式给出 Outcome。</summary>
        public AssistantStartResult TryStartResult { get; init; } = AssistantStartResult.Started;

        public bool PreemptResult { get; init; } = true;

        public int TryStartCalls { get; private set; }

        public int PreemptCalls { get; private set; }

        public bool? AllowFallbackReceived { get; private set; }

        public Task HangUpAsync() => Task.CompletedTask;

        public Task<AssistantStartResult> TryStartAsync(CancellationToken ct)
        {
            TryStartCalls++;
            return Task.FromResult(TryStartResult);
        }

        public Task<bool> PreemptForPttAsync(bool allowFallback, CancellationToken ct)
        {
            PreemptCalls++;
            AllowFallbackReceived = allowFallback;
            return Task.FromResult(PreemptResult);
        }
    }

    private sealed class RecordingSpeech : ISpeechService
    {
        public List<string> Cues { get; } = [];

        public List<CuePriority> Priorities { get; } = [];

        public bool IsEnabled { get; set; } = true;

        public void Enqueue(string text, CuePriority priority = CuePriority.Normal)
        {
            Cues.Add(text);
            Priorities.Add(priority);
        }

        public Task<PreviewResult> PreviewAsync(
            string text,
            SynthesisOptions options,
            CancellationToken cancellationToken) => Task.FromResult(PreviewResult.Silent);

        public Task SpeakAsync(string text, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PreloadAsync(IEnumerable<string> texts, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public void CancelAll()
        {
        }
    }

    private sealed class RecordingSink : IPipelineEffectSink
    {
        public List<TransitionResult> Accepted { get; } = [];

        public List<PipelineEvent> Ignored { get; } = [];

        public List<Exception> Failures { get; } = [];

        public void Record(PipelineEvent source, TransitionResult result)
        {
            ArgumentNullException.ThrowIfNull(source);
            Accepted.Add(result);
        }

        public void RecordIgnored(PipelineEvent source) => Ignored.Add(source);

        public void RecordFailure(PipelineEvent source, Exception error)
        {
            ArgumentNullException.ThrowIfNull(source);
            Failures.Add(error);
        }
    }
}
