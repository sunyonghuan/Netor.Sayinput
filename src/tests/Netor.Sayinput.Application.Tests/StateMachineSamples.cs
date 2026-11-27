using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

internal static class StateMachineSamples
{
    public static AudioSegment Segment { get; } = new()
    {
        Samples = new float[] { 0.1f },
        SampleRate = 16_000,
        CapturedAt = DateTimeOffset.UnixEpoch,
        VoicedSeconds = 0.2,
    };

    public static Reminder Reminder { get; } = new()
    {
        Id = Guid.Parse("00000000-0000-0000-0000-000000000001"),
        Text = "喝水",
        FireAt = DateTimeOffset.UnixEpoch,
    };

    public static SegmentReadyEvent SegmentReady() => new(Segment);

    public static SendRequestedEvent Send(bool enter = true, SendSource source = SendSource.PanelButton, string requestId = "req-1") =>
        new(enter, source, requestId);

    public static AppStateMachine Reach(AppState state)
    {
        var machine = new AppStateMachine();
        if (state == AppState.Bootstrapping)
            return machine;

        if (state == AppState.Degraded)
        {
            machine.Transition(new RuntimeCheckFailedEvent([new MissingAsset("vad", "VAD", "缺少模型")]));
            return machine;
        }

        machine.Transition(new RuntimeCheckPassedEvent());
        if (state == AppState.Sleeping)
            return machine;

        if (state == AppState.Stopping)
        {
            machine.Transition(new QuitRequestedEvent(false));
            return machine;
        }

        if (state == AppState.Faulted)
        {
            machine.Transition(new FatalErrorEvent(new InvalidOperationException("boom")));
            return machine;
        }

        if (state == AppState.NagListening)
        {
            machine.Transition(new NagStartedEvent(Reminder));
            return machine;
        }

        machine.Transition(new PttPressedEvent());
        if (state == AppState.Warming)
            return machine;

        machine.Transition(new WarmupCompletedEvent(1, 10));
        if (state == AppState.Listening)
            return machine;

        if (state == AppState.Reminding)
        {
            machine.Transition(new EnterReminderEvent());
            return machine;
        }

        if (state == AppState.Transcribing)
        {
            machine.Transition(SegmentReady());
            return machine;
        }

        machine.Transition(Send());
        if (state == AppState.Polishing)
            return machine;

        machine.Transition(new PolishCompletedEvent(new PolishResult
        {
            Text = "书面语",
            Mode = PolishMode.Light,
        }));
        return machine;
    }
}
