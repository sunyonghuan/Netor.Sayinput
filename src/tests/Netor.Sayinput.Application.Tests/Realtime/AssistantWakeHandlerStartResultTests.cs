using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.Audio;
using Netor.Sayinput.Application.Realtime;
using Netor.Sayinput.Application.Tests.Services;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.Realtime;

/// <summary>
/// 闭环修正 A：<see cref="AssistantWakeHandler.TryStartAsync"/> 各失败点必须返回可区分的
/// <see cref="AssistantStartOutcome"/> 与面向用户的原因，而不是统一的 false。
/// </summary>
[TestClass]
public sealed class AssistantWakeHandlerStartResultTests
{
    private const string ProviderId = "rt-test";

    private static (AssistantWakeHandler Handler, FakeRealtimeSession Session) Create(
        bool assistantEnabled = true,
        bool hasProvider = true,
        bool allowFallback = true)
    {
        var options = new AppOptions
        {
            Assistant = new AssistantOptions
            {
                Enabled = assistantEnabled,
                AllowDictationFallback = allowFallback,
            },
        };
        var session = new FakeRealtimeSession();
        var machine = new AssistantCallStateMachine();
        var dispatcher = new AiToolDispatcher(new AiToolRegistry(Array.Empty<IAiToolProvider>()));
        AssistantSessionOrchestrator? orchestrator = null;
        var hangUp = new HangUpTool(s => orchestrator!.HandleHangUpRequested(s));
        orchestrator = new AssistantSessionOrchestrator(machine, dispatcher, hangUp);
        var registry = new FakeRegistry(hasProvider ? ProviderId : null);
        var handler = new AssistantWakeHandler(
            orchestrator,
            new AssistantUplinkPump(),
            new FakeFactory(session),
            registry,
            options,
            new FakeAudioCapture(),
            new AiToolRegistry(Array.Empty<IAiToolProvider>()),
            logger: NullLogger<AssistantWakeHandler>.Instance);
        return (handler, session);
    }

    [TestMethod]
    public async Task TryStartAsync_AssistantDisabled_ReturnsDisabled()
    {
        var (handler, session) = Create(assistantEnabled: false);

        var result = await handler.TryStartAsync(CancellationToken.None);

        Assert.AreEqual(AssistantStartOutcome.Disabled, result.Outcome);
        Assert.AreEqual(AssistantSpeechText.Disabled, result.Reason);
        Assert.AreEqual(0, session.StartCount);
    }

    [TestMethod]
    public async Task TryStartAsync_NoRealtimeProvider_ReturnsNoRealtimeProvider()
    {
        var (handler, session) = Create(hasProvider: false);

        var result = await handler.TryStartAsync(CancellationToken.None);

        Assert.AreEqual(AssistantStartOutcome.NoRealtimeProvider, result.Outcome);
        Assert.AreEqual(AssistantSpeechText.NoRealtimeProvider, result.Reason);
        Assert.AreEqual(0, session.StartCount);
    }

    [TestMethod]
    public async Task TryStartAsync_ConnectThrows_ReturnsConnectFailedWithExceptionMessage()
    {
        var (handler, session) = Create();
        session.StartBehavior = _ => throw new InvalidOperationException("boom-key-missing");

        var result = await handler.TryStartAsync(CancellationToken.None);

        Assert.AreEqual(AssistantStartOutcome.ConnectFailed, result.Outcome);
        StringAssert.Contains(result.Reason, AssistantSpeechText.ConnectFailed);
        StringAssert.Contains(result.Reason, "boom-key-missing");
        Assert.IsFalse(handler.IsActive);
    }

    [TestMethod]
    public async Task TryStartAsync_Success_ReturnsStartedAndActivates()
    {
        var (handler, session) = Create();

        var result = await handler.TryStartAsync(CancellationToken.None);

        Assert.AreEqual(AssistantStartOutcome.Started, result.Outcome);
        Assert.IsNull(result.Reason);
        Assert.IsTrue(result.IsStarted);
        Assert.IsTrue(handler.IsActive);
        Assert.AreEqual(1, session.StartCount);

        // 已活跃时幂等：再次调用不重复建连。
        var again = await handler.TryStartAsync(CancellationToken.None);
        Assert.IsTrue(again.IsStarted);
        Assert.AreEqual(1, session.StartCount);
        await handler.DisposeAsync();
    }

    private sealed class FakeFactory(IRealtimeConversationSession session) : IRealtimeConversationSessionFactory
    {
        public IRealtimeConversationSession Create(string sessionId, string providerId) => session;
    }

    private sealed class FakeRegistry(string? activeId) : IProviderRegistry
    {
        public IReadOnlyList<RegisteredProvider> Scan() => [];

        public IReadOnlyList<RegisteredProvider> Providers => [];

        public ProviderDescriptor? Active(ProviderSlot slot)
            => slot == ProviderSlot.Realtime && activeId is not null ? NewRealtimeDescriptor(activeId) : null;

        public void SetActive(ProviderSlot slot, string? providerId)
        {
        }

        private static ProviderDescriptor NewRealtimeDescriptor(string id) => new()
        {
            Id = id,
            Name = id,
            Version = "1.0.0",
            Slot = ProviderSlot.Realtime,
            DirectoryPath = string.Empty,
            Runtimes = [],
            Capabilities = new ProviderCapabilities(),
            Fields = [],
        };
    }

    private sealed class FakeAudioCapture : IAudioCapture
    {
        public bool IsRunning { get; private set; }

        public bool PttGate { get; set; }

        public bool KeywordSpottingEnabled { get; set; }

        public bool ContinuousUplinkEnabled { get; set; }

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public IReadOnlyList<AudioDevice> EnumerateDevices() => [];

        public Task SwitchDeviceAsync(string? deviceId, CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
