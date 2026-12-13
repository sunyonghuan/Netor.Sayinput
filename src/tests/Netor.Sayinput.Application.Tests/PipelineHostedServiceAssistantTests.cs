using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.Realtime;
using Netor.Sayinput.Application.StateMachine;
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
        PipelineChannel pipeline, AppStateMachine machine, RecordingSink sink, FakeAssistantWakeHandler fake)
        // 参数顺序：channel, machine, sink, executor, deferred, options, sessions, logger, streaming, assistant
        => new(pipeline, machine, sink, null, null, null, null, null, null, fake);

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
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = true };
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
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, IsActive = true, TryStartResult = true };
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
    public async Task RunAsync_AssistantModeCommand_StartsAssistantAndSkipsStateMachine()
    {
        var pipeline = new PipelineChannel();
        var machine = StateMachineSamples.Reach(AppState.Sleeping);
        var sink = new RecordingSink();
        var fake = new FakeAssistantWakeHandler { IsEnabled = true, TryStartResult = true };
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

    private sealed class FakeAssistantWakeHandler : IAssistantWakeHandler
    {
        public bool IsEnabled { get; init; }

        public bool IsActive { get; init; }

        public bool TryStartResult { get; init; } = true;

        public bool PreemptResult { get; init; } = true;

        public int TryStartCalls { get; private set; }

        public int PreemptCalls { get; private set; }

        public bool? AllowFallbackReceived { get; private set; }

        public Task<bool> TryStartAsync(CancellationToken ct)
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
