using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.Speech;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;
namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class PipelineHostedServiceTests
{
    [TestMethod]
    public async Task RunAsync_AcceptsEventAndRecordsEffectsInOrder()
    {
        var pipeline = new PipelineChannel();
        var machine = new AppStateMachine();
        var sink = new RecordingSink();
        var service = new PipelineHostedService(pipeline, machine, sink);

        await pipeline.WriteAsync(new RuntimeCheckPassedEvent());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.AreEqual(AppState.Sleeping, machine.Current.Status);
        Assert.HasCount(1, sink.Accepted);
        Assert.IsInstanceOfType<StartAudioCaptureEffect>(Assert.ContainsSingle(sink.Accepted[0].Effects));
        Assert.HasCount(0, sink.Ignored);
        Assert.HasCount(0, sink.Failures);
    }

    [TestMethod]
    public async Task RunAsync_IgnoredEvent_KeepsStateAndContinues()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var service = new PipelineHostedService(pipeline, machine, sink);

        await pipeline.WriteAsync(StateMachineSamples.SegmentReady());
        await pipeline.WriteAsync(new QuitRequestedEvent(false));
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.AreEqual(AppState.Stopping, machine.Current.Status);
        Assert.HasCount(1, sink.Ignored);
        Assert.IsInstanceOfType<SegmentReadyEvent>(sink.Ignored[0]);
        Assert.HasCount(1, sink.Accepted);
    }

    [TestMethod]
    public async Task RunAsync_WhenCancelled_StopsWithoutInventingShutdown()
    {
        var pipeline = new PipelineChannel();
        var machine = new AppStateMachine();
        var sink = new RecordingSink();
        var service = new PipelineHostedService(pipeline, machine, sink);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await service.RunAsync(cts.Token);

        Assert.AreEqual(AppState.Bootstrapping, machine.Current.Status);
        Assert.HasCount(0, sink.Accepted);
    }

    [TestMethod]
    public async Task RunAsync_Terminate_ExitsAfterRecordingAndLeavesLaterEvents()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Stopping);
        var sink = new RecordingSink();
        var service = new PipelineHostedService(pipeline, machine, sink);

        await pipeline.WriteAsync(new ShutdownCompletedEvent());
        await pipeline.WriteAsync(new PttPressedEvent());
        await service.RunAsync(CancellationToken.None);

        Assert.AreEqual(AppState.Stopping, machine.Current.Status);
        Assert.IsTrue(Assert.ContainsSingle(sink.Accepted).Terminate);
        Assert.AreEqual(1, pipeline.Reader.Count);
    }

    [TestMethod]
    public async Task RunAsync_SingleEventFailure_DoesNotStopLoop()
    {
        var pipeline = new PipelineChannel();
        var machine = new AppStateMachine();
        var sink = new RecordingSink { FailOnAccepted = true };
        var service = new PipelineHostedService(pipeline, machine, sink);

        await pipeline.WriteAsync(new RuntimeCheckPassedEvent());
        await pipeline.WriteAsync(new QuitRequestedEvent(false));
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.AreEqual(AppState.Stopping, machine.Current.Status);
        Assert.HasCount(2, sink.Failures);
        Assert.HasCount(2, sink.Accepted);
    }

    [TestMethod]
    public async Task RunAsync_FatalError_RecordsDumpWithoutSecondTransition()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Listening);
        var sink = new RecordingSink();
        var service = new PipelineHostedService(pipeline, machine, sink);
        var error = new InvalidOperationException("boom");

        await pipeline.WriteAsync(new FatalErrorEvent(error));
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.AreEqual(AppState.Faulted, machine.Current.Status);
        var effect = Assert.IsInstanceOfType<WriteDumpEffect>(Assert.ContainsSingle(sink.Accepted[0].Effects));
        Assert.AreSame(error, effect.Error);
        Assert.HasCount(0, sink.Failures);
    }

    [TestMethod]
    public async Task RunAsync_DrainsBufferedEventsAfterWriterCompletes()
    {
        var pipeline = new PipelineChannel();
        var machine = new AppStateMachine();
        var sink = new RecordingSink();
        var service = new PipelineHostedService(pipeline, machine, sink);

        await pipeline.WriteAsync(new RuntimeCheckPassedEvent());
        await pipeline.WriteAsync(new QuitRequestedEvent(false));
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        Assert.HasCount(2, sink.Accepted);
        Assert.AreEqual(AppState.Stopping, machine.Current.Status);
    }

    [TestMethod]
    public async Task RunAsync_TranscriptionThrows_RecoversAndAcceptsNextSegment()
    {
        await AssertTranscriptionRecoveryAsync(new InvalidOperationException("inference failed"));
    }

    [TestMethod]
    public async Task RunAsync_IndependentCancellation_RecoversAndAcceptsNextSegment()
    {
        await AssertTranscriptionRecoveryAsync(new OperationCanceledException("engine timeout"));
    }

    private static async Task AssertTranscriptionRecoveryAsync(Exception error)
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Listening);
        var sink = new RecordingSink();
        var executor = new FailingTranscriptionExecutor(error);
        var service = new PipelineHostedService(pipeline, machine, sink, executor);
        await pipeline.WriteAsync(StateMachineSamples.SegmentReady());
        await pipeline.WriteAsync(StateMachineSamples.SegmentReady());
        // 即使写端已经关闭，失败恢复也不依赖重新入队。
        pipeline.TryComplete();

        await service.RunAsync(CancellationToken.None);

        Assert.AreEqual(2, executor.Attempts);
        Assert.AreEqual(AppState.Listening, machine.Current.Status);
        Assert.HasCount(2, sink.Failures);
        Assert.HasCount(4, sink.Accepted);
        Assert.HasCount(0, sink.Ignored);
    }

    private sealed class FailingTranscriptionExecutor(Exception error) : IPipelineEffectExecutor
    {
        public int Attempts { get; private set; }

        public Task ExecuteAsync(PipelineEvent source, TransitionResult result, CancellationToken ct)
        {
            if (result.Effects.Any(effect => effect is SubmitTranscriptionEffect))
            {
                Attempts++;
                return Task.FromException(error);
            }

            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task RunAsync_SegmentWhileStreamingActive_IsHeldAndNotTranscribed()
    {
        // 流式会话已持有本轮全部音频。VAD 段是同一段声音的另一种切法，
        // 两条路都送下去就是同一句话进缓冲两次，而且两份文本的分段边界不同。
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Listening);
        var sink = new RecordingSink();
        var streaming = new FakeStreaming { IsActive = true };
        var service = new PipelineHostedService(
            pipeline, machine, sink, sessions: null, logger: null, streaming: streaming);

        await pipeline.WriteAsync(StateMachineSamples.SegmentReady());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        // 状态机不能因此跑到 Transcribing：那一格没有「这轮没转写」的出口，
        // 进去就只能靠一个不存在的事件推回来。
        Assert.AreEqual(AppState.Listening, machine.Current.Status);
        Assert.HasCount(0, sink.Accepted);
        Assert.HasCount(1, streaming.Held);
    }

    [TestMethod]
    public async Task RunAsync_SegmentWithoutStreaming_StaysOnNormalPath()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Listening);
        var sink = new RecordingSink();
        var streaming = new FakeStreaming { IsActive = false };
        var service = new PipelineHostedService(
            pipeline, machine, sink, sessions: null, logger: null, streaming: streaming);

        await pipeline.WriteAsync(StateMachineSamples.SegmentReady());
        Assert.IsTrue(pipeline.TryComplete());
        await service.RunAsync(CancellationToken.None);

        // 无流式会话时必须完全回到原路径（AC-8）：进 Transcribing 并提交转写。
        Assert.AreEqual(AppState.Transcribing, machine.Current.Status);
        Assert.HasCount(0, streaming.Held);
    }

    private sealed class FakeStreaming : IStreamingTranscriptionCoordinator
    {
        public bool IsActive { get; init; }

        public List<AudioSegment> Held { get; } = [];

        public void Accept(ReadOnlySpan<float> samples, int sampleRate)
        {
        }

        public bool TryStart(string biasContext) => false;

        public Task<string?> SealAsync(CancellationToken ct) => Task.FromResult<string?>(null);

        public Task CancelAsync(CancellationToken ct) => Task.CompletedTask;

        public void ClearPreview()
        {
        }

        public void HoldSegment(AudioSegment segment) => Held.Add(segment);

        public IReadOnlyList<AudioSegment> TakeHeldSegments()
        {
            var taken = Held.ToArray();
            Held.Clear();
            return taken;
        }
    }

    private sealed class RecordingSink : IPipelineEffectSink
    {
        public List<TransitionResult> Accepted { get; } = [];

        public List<PipelineEvent> Ignored { get; } = [];

        public List<Exception> Failures { get; } = [];

        public bool FailOnAccepted { get; init; }

        public void Record(PipelineEvent source, TransitionResult result)
        {
            ArgumentNullException.ThrowIfNull(source);
            Accepted.Add(result);
            if (FailOnAccepted)
                throw new InvalidOperationException(source.GetType().Name);
        }

        public void RecordIgnored(PipelineEvent source) => Ignored.Add(source);

        public void RecordFailure(PipelineEvent source, Exception error)
        {
            ArgumentNullException.ThrowIfNull(source);
            Failures.Add(error);
        }
    }
}
