using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class AppStateMachineTests
{
    [TestMethod]
    [DynamicData(nameof(LegalCases))]
    public void LegalTransition_MatchesContract(
        string id,
        AppState from,
        PipelineEvent evt,
        AppState next,
        string effects,
        bool terminate)
    {
        var machine = StateMachineSamples.Reach(from);
        var result = machine.Transition(evt);

        Assert.IsTrue(result.Accepted, id);
        Assert.AreEqual(from, result.Previous, id);
        Assert.AreEqual(next, result.Next, id);
        Assert.AreEqual(next, machine.Current.Status, id);
        Assert.AreEqual(terminate, result.Terminate, id);
        Assert.IsTrue(result.Previous != result.Next || from == next, id);
        AssertEffectNames(result.Effects, effects, id);
    }

    public static IEnumerable<(string Id, AppState From, PipelineEvent Event, AppState Next, string Effects, bool Terminate)> LegalCases()
    {
        var segment = StateMachineSamples.SegmentReady();
        var send = StateMachineSamples.Send();
        var nag = new NagStartedEvent(StateMachineSamples.Reminder);
        var quit = new QuitRequestedEvent(false);
        var warning = new WarningRaisedEvent("注意", TimeSpan.FromSeconds(2), "req-1");
        yield return ("TC-SM-01", AppState.Bootstrapping, new RuntimeCheckPassedEvent(), AppState.Sleeping, "StartAudioCapture", false);
        yield return ("TC-SM-02", AppState.Bootstrapping, new RuntimeCheckFailedEvent([new MissingAsset("vad", "VAD", "缺少")]), AppState.Degraded, "BroadcastSnapshot", false);
        yield return ("TC-SM-03", AppState.Degraded, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-04", AppState.Sleeping, new PttPressedEvent(), AppState.Warming, "StartWarmup", false);
        yield return ("TC-SM-05", AppState.Sleeping, new WakeWordDetectedEvent("小月", false), AppState.Warming, "StartWarmup+Speak", false);
        yield return ("TC-SM-06", AppState.Sleeping, nag, AppState.NagListening, "BroadcastSnapshot", false);
        yield return ("TC-SM-07", AppState.Warming, new WarmupCompletedEvent(7, 12), AppState.Listening, "OpenPttGate", false);
        yield return ("TC-SM-08", AppState.Warming, new WarmupFailedEvent(7, "fail"), AppState.Sleeping, "Speak", false);
        yield return ("TC-SM-09", AppState.Listening, segment, AppState.Transcribing, "SubmitTranscription", false);
        yield return ("TC-SM-10", AppState.Listening, send, AppState.Polishing, "RunPolish", false);
        yield return ("TC-SM-11", AppState.Listening, new PttReleasedEvent(0.4), AppState.Polishing, "RunPolish", false);
        yield return ("TC-SM-12", AppState.Listening, new EnterReminderEvent(), AppState.Reminding, "ClearBuffer+Speak", false);
        yield return ("TC-SM-13", AppState.Listening, new IdleTimeoutEvent("idle"), AppState.Sleeping, "ClearBuffer+UnloadModel", false);
        yield return ("TC-SM-14", AppState.Listening, nag, AppState.NagListening, "BroadcastSnapshot", false);
        yield return ("TC-SM-15", AppState.Transcribing, new TranscriptionSucceededEvent(new TranscriptionResult { Text = "原文" }, StateMachineSamples.Segment), AppState.Listening, "BroadcastSnapshot", false);
        yield return ("TC-SM-16", AppState.Transcribing, new TranscriptionFailedEvent("asr"), AppState.Listening, "BroadcastSnapshot", false);
        yield return ("TC-SM-17", AppState.Transcribing, segment, AppState.Transcribing, "", false);
        yield return ("TC-SM-18", AppState.Polishing, new PolishCompletedEvent(new PolishResult { Text = "书面", Mode = PolishMode.Light }), AppState.Injecting, "RunInjection", false);
        yield return ("TC-SM-19", AppState.Polishing, new PolishFailedEvent("polish"), AppState.Injecting, "RunInjection", false);
        yield return ("TC-SM-20", AppState.Injecting, new InjectSucceededEvent("req-1"), AppState.Listening, "SaveAudio+ClearBuffer", false);
        yield return ("TC-SM-21", AppState.Injecting, new InjectFailedEvent(InjectResult.NotDispatched(InjectOutcome.TargetNotFound), "req-1"), AppState.Listening, "BroadcastSnapshot", false);
        yield return ("TC-SM-22", AppState.Reminding, segment, AppState.Transcribing, "SubmitTranscription", false);
        yield return ("TC-SM-23", AppState.Reminding, send, AppState.Polishing, "RunPolish", false);
        yield return ("TC-SM-24", AppState.Reminding, new ExitToDictationEvent(), AppState.Listening, "BroadcastSnapshot", false);
        yield return ("TC-SM-25", AppState.Reminding, new IdleTimeoutEvent("idle"), AppState.Sleeping, "UnloadModel", false);
        yield return ("TC-SM-26", AppState.NagListening, segment, AppState.Transcribing, "SubmitTranscription", false);
        yield return ("TC-SM-55", AppState.Transcribing, new NagUtteranceEvent(), AppState.NagListening, "BroadcastSnapshot", false);
        yield return ("TC-SM-27", AppState.NagListening, new NagAcknowledgedEvent(), AppState.Sleeping, "UnloadModel", false);
        yield return ("TC-SM-28", AppState.NagListening, new NagFinishedEvent(false), AppState.Sleeping, "UnloadModel", false);
        yield return ("TC-SM-29", AppState.Sleeping, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-30", AppState.Listening, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-31", AppState.Stopping, new ShutdownCompletedEvent(), AppState.Stopping, "", true);
        yield return ("TC-SM-32", AppState.Warming, segment, AppState.Warming, "", false);
        yield return ("TC-SM-33", AppState.Transcribing, send, AppState.Transcribing, "", false);
        yield return ("TC-SM-34", AppState.Injecting, segment, AppState.Injecting, "", false);
        yield return ("TC-SM-35", AppState.Warming, new PttReleasedEvent(0.2), AppState.Warming, "", false);
        yield return ("TC-SM-36", AppState.Warming, new PttCancelledEvent("short"), AppState.Warming, "", false);
        yield return ("TC-SM-37", AppState.Listening, new PttCancelledEvent("watchdog"), AppState.Polishing, "RunPolish", false);
        yield return ("TC-SM-38", AppState.Transcribing, new PttReleasedEvent(0.5), AppState.Transcribing, "", false);
        yield return ("TC-SM-39", AppState.Transcribing, new PttCancelledEvent("short"), AppState.Transcribing, "", false);
        yield return ("TC-SM-40", AppState.Polishing, segment, AppState.Polishing, "", false);
        yield return ("TC-SM-41", AppState.Warming, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-42", AppState.Listening, new PttPressedEvent(), AppState.Listening, "", false);
        yield return ("TC-SM-43", AppState.Transcribing, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-44", AppState.Polishing, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-45", AppState.Injecting, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-46", AppState.Reminding, nag, AppState.NagListening, "BroadcastSnapshot", false);
        yield return ("TC-SM-47", AppState.Reminding, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-48", AppState.NagListening, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-50", AppState.Injecting, new InjectCopiedForManualPasteEvent("文本", "req-1"), AppState.Listening, "BroadcastSnapshot", false);
        foreach (var state in new[]
        {
            AppState.Sleeping, AppState.Warming, AppState.Listening, AppState.Transcribing,
            AppState.Polishing, AppState.Injecting, AppState.Reminding, AppState.NagListening,
        })
        {
            yield return ("TC-SM-51-" + state, state, warning, state, "", false);
        }

        yield return ("TC-SM-52", AppState.Warming, new WarmupStartedEvent(42), AppState.Warming, "", false);
    }

    private static void AssertEffectNames(IReadOnlyList<PipelineEffect> actual, string expected, string id)
    {
        if (expected.Length == 0)
        {
            Assert.HasCount(0, actual);
            return;
        }

        var names = expected.Split('+');
        Assert.HasCount(names.Length, actual);
        for (var i = 0; i < names.Length; i++)
        {
            var actualName = actual[i].GetType().Name;
            Assert.IsTrue(actualName.EndsWith("Effect", StringComparison.Ordinal), id);
            Assert.AreEqual(names[i], actualName[..^"Effect".Length], id);
        }
    }
}
