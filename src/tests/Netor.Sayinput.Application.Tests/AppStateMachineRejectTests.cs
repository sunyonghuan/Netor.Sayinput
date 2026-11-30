using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class AppStateMachineRejectTests
{
    [TestMethod]
    [DynamicData(nameof(IllegalCases))]
    public void IllegalTransition_IsIgnored(string id, AppState from, PipelineEvent evt)
    {
        var machine = StateMachineSamples.Reach(from);
        var before = machine.Current;
        var result = machine.Transition(evt);

        Assert.AreSame(TransitionResult.Ignored, result, id);
        Assert.AreSame(before, machine.Current, id);
        Assert.AreEqual(from, machine.Current.Status, id);
    }

    [TestMethod]
    [DynamicData(nameof(FatalStates))]
    public void FatalError_FromAnyState_GoesFaultedAndWritesDump(AppState from)
    {
        var machine = StateMachineSamples.Reach(from);
        var error = new InvalidOperationException(from.ToString());
        var result = machine.Transition(new FatalErrorEvent(error));

        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Faulted, result.Next);
        var dump = Assert.ContainsSingle(result.Effects);
        var effect = Assert.IsInstanceOfType<WriteDumpEffect>(dump);
        Assert.AreSame(error, effect.Error);
        Assert.IsFalse(machine.PttGate);
        Assert.IsFalse(machine.AudioCaptureRunning);
    }

    [TestMethod]
    public void WarningRaised_OnRunningState_UpdatesWarningOnly()
    {
        var machine = StateMachineSamples.Reach(AppState.Listening);
        var at = DateTimeOffset.Parse("2026-11-28T00:00:00Z");
        var result = machine.Transition(new WarningRaisedEvent("粘贴", TimeSpan.FromSeconds(3), "req-9") { At = at });

        Assert.IsTrue(result.Accepted);
        Assert.HasCount(0, result.Effects);
        Assert.AreEqual(AppState.Listening, machine.Current.Status);
        Assert.AreEqual("粘贴", machine.Current.Warning?.Text);
        Assert.AreEqual(at.AddSeconds(3), machine.Current.Warning?.ExpiresAt);
    }

    [TestMethod]
    public void RuntimeCheckFailed_UpdatesRuntimeSnapshot()
    {
        var missing = new MissingAsset("asr", "ASR", "缺少模型");
        var machine = new AppStateMachine();
        var result = machine.Transition(new RuntimeCheckFailedEvent([missing]));

        Assert.AreEqual(AppState.Degraded, result.Next);
        Assert.IsFalse(machine.Current.Runtime.IsReady);
        Assert.AreSame(missing, Assert.ContainsSingle(machine.Current.Runtime.Missing));
        Assert.IsFalse(machine.AudioCaptureRunning);
        Assert.IsFalse(machine.PttGate);
    }

    [TestMethod]
    public void SendRequested_IsCarriedIntoInjection()
    {
        var machine = StateMachineSamples.Reach(AppState.Listening);
        machine.Transition(StateMachineSamples.Send(enter: true, source: SendSource.VoiceCommand, requestId: "send-7"));
        var result = machine.Transition(new PolishCompletedEvent(new PolishResult { Text = "好", Mode = PolishMode.Light }));
        var effect = Assert.IsInstanceOfType<RunInjectionEffect>(Assert.ContainsSingle(result.Effects));

        Assert.IsTrue(effect.Enter);
        Assert.AreEqual("send-7", effect.RequestId);
        Assert.AreEqual(SendSource.VoiceCommand, effect.Source);
    }

    [TestMethod]
    public void PttReleased_DoesNotInventRequestIdOrEnter()
    {
        var machine = StateMachineSamples.Reach(AppState.Listening);
        machine.Transition(new PttReleasedEvent(1));
        var result = machine.Transition(new PolishFailedEvent("fallback"));
        var effect = Assert.IsInstanceOfType<RunInjectionEffect>(Assert.ContainsSingle(result.Effects));

        Assert.IsFalse(effect.Enter);
        Assert.AreEqual("", effect.RequestId);
        Assert.AreEqual(SendSource.PttRelease, effect.Source);
    }

    [TestMethod]
    public void PendingSend_SurvivesTranscriptionCompletion()
    {
        var machine = StateMachineSamples.Reach(AppState.Transcribing);
        machine.Transition(StateMachineSamples.Send(enter: false, source: SendSource.PttRelease, requestId: "later"));
        Assert.IsTrue(machine.PendingSend);

        var result = machine.Transition(new TranscriptionSucceededEvent(
            new TranscriptionResult { Text = "一句" },
            StateMachineSamples.Segment));

        Assert.AreEqual(AppState.Listening, result.Next);
        Assert.IsTrue(machine.PendingSend);
        Assert.AreEqual("later", machine.PendingRequestId);
    }

    [TestMethod]
    public void WarmupRelease_IsRememberedUntilOrchestratorConsumesIt()
    {
        var machine = StateMachineSamples.Reach(AppState.Warming);
        machine.Transition(new PttReleasedEvent(0.3));
        machine.Transition(new WarmupStartedEvent(99));
        var result = machine.Transition(new WarmupCompletedEvent(99, 5));

        Assert.AreEqual(AppState.Listening, result.Next);
        Assert.IsTrue(machine.ReleasedDuringWarmup);
        Assert.AreEqual(99L, machine.WarmupToken);
        Assert.IsTrue(machine.PttGate);
    }

    [TestMethod]
    public void WarmupStarted_OutsideWarming_IsIgnored()
    {
        var machine = StateMachineSamples.Reach(AppState.Listening);
        var before = machine.Current;
        var result = machine.Transition(new WarmupStartedEvent(5));

        Assert.AreSame(TransitionResult.Ignored, result);
        Assert.AreSame(before, machine.Current);
        Assert.IsNull(machine.WarmupToken);
    }

    [TestMethod]
    public void NagUnload_DependsOnWakeSource()
    {
        var fromSleep = StateMachineSamples.Reach(AppState.NagListening);
        Assert.IsTrue(fromSleep.WokenByNag);
        fromSleep.KeepModelResident = false;
        var slept = fromSleep.Transition(new NagAcknowledgedEvent());
        Assert.IsInstanceOfType<UnloadModelEffect>(Assert.ContainsSingle(slept.Effects));

        var fromListening = StateMachineSamples.Reach(AppState.Listening);
        fromListening.Transition(new NagStartedEvent(StateMachineSamples.Reminder));
        Assert.IsFalse(fromListening.WokenByNag);
        var kept = fromListening.Transition(new NagAcknowledgedEvent());
        Assert.HasCount(0, kept.Effects);
        Assert.AreEqual(AppState.Sleeping, kept.Next);

        var explicitFinish = StateMachineSamples.Reach(AppState.Listening);
        explicitFinish.Transition(new NagStartedEvent(StateMachineSamples.Reminder));
        explicitFinish.KeepModelResident = false;
        var forced = explicitFinish.Transition(new NagFinishedEvent(true));
        Assert.IsInstanceOfType<UnloadModelEffect>(Assert.ContainsSingle(forced.Effects));
    }

    [TestMethod]
    public void WakeCues_FollowColdAndHotContract()
    {
        var cold = StateMachineSamples.Reach(AppState.Sleeping);
        var coldResult = cold.Transition(new WakeWordDetectedEvent("小月", false));
        var coldSpeak = Assert.IsInstanceOfType<SpeakEffect>(coldResult.Effects[1]);
        Assert.AreEqual(AppStateMachine.ColdWakeCue, coldSpeak.Text);

        var hot = StateMachineSamples.Reach(AppState.Sleeping);
        var first = hot.Transition(new WakeWordDetectedEvent("小月", true));
        hot.Transition(new WarmupFailedEvent(1, "retry"));
        var second = hot.Transition(new WakeWordDetectedEvent("小月", true));

        Assert.IsTrue(AppStateMachine.HotWakeCues.Contains(Assert.IsInstanceOfType<SpeakEffect>(first.Effects[1]).Text));
        Assert.IsTrue(AppStateMachine.HotWakeCues.Contains(Assert.IsInstanceOfType<SpeakEffect>(second.Effects[1]).Text));
    }

    [TestMethod]
    public void Invariants_GateCaptureAndStopping()
    {
        var sleeping = StateMachineSamples.Reach(AppState.Sleeping);
        Assert.IsFalse(sleeping.PttGate);
        Assert.IsTrue(sleeping.AudioCaptureRunning);

        var listening = StateMachineSamples.Reach(AppState.Listening);
        Assert.IsTrue(listening.PttGate);

        var degraded = StateMachineSamples.Reach(AppState.Degraded);
        Assert.IsFalse(degraded.AudioCaptureRunning);

        var stopping = StateMachineSamples.Reach(AppState.Stopping);
        Assert.AreSame(TransitionResult.Ignored, stopping.Transition(new PttPressedEvent()));
        Assert.AreEqual(AppState.Stopping, stopping.Current.Status);
        Assert.IsFalse(stopping.AudioCaptureRunning);
    }

    [TestMethod]
    public void WarmupCancel_IsRememberedUntilWarmupEnds()
    {
        var machine = StateMachineSamples.Reach(AppState.Warming);
        var result = machine.Transition(new PttCancelledEvent("short"));

        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Warming, result.Next);
        Assert.HasCount(0, result.Effects);
        Assert.IsTrue(machine.CancelledDuringWarmup);
    }


    public static IEnumerable<(string Id, AppState From, PipelineEvent Event)> IllegalCases()
    {
        var segment = StateMachineSamples.SegmentReady();
        var wake = new WakeWordDetectedEvent("小月", false);
        var press = new PttPressedEvent();
        yield return ("TC-SMX-01", AppState.Sleeping, segment);
        yield return ("TC-SMX-02", AppState.Sleeping, new PolishCompletedEvent(new PolishResult { Text = "x", Mode = PolishMode.Light }));
        yield return ("TC-SMX-03", AppState.Degraded, press);
        yield return ("TC-SMX-04", AppState.Degraded, wake);
        yield return ("TC-SMX-05", AppState.Degraded, segment);
        yield return ("TC-SMX-06", AppState.Stopping, press);
        yield return ("TC-SMX-07", AppState.Stopping, segment);
        yield return ("TC-SMX-08", AppState.Bootstrapping, segment);
        yield return ("TC-SMX-09", AppState.Warming, StateMachineSamples.Send());
        yield return ("TC-SMX-10", AppState.Listening, new NagAcknowledgedEvent());
        yield return ("TC-SMX-11", AppState.Transcribing, new EnterReminderEvent());
        yield return ("TC-SMX-12", AppState.Polishing, press);
        yield return ("TC-SMX-13", AppState.Injecting, wake);
        yield return ("TC-SMX-14", AppState.Reminding, press);
        yield return ("TC-SMX-15", AppState.NagListening, press);
        yield return ("TC-SMX-16", AppState.Faulted, press);
        yield return ("TC-SMX-17", AppState.Bootstrapping, new WarningRaisedEvent("x", TimeSpan.FromSeconds(1)));
        yield return ("TC-SMX-18", AppState.Degraded, new WarningRaisedEvent("x", TimeSpan.FromSeconds(1)));
        yield return ("TC-SMX-19", AppState.Stopping, new WarningRaisedEvent("x", TimeSpan.FromSeconds(1)));
        yield return ("TC-SMX-20", AppState.Faulted, new WarningRaisedEvent("x", TimeSpan.FromSeconds(1)));
        yield return ("TC-SMX-21", AppState.Listening, new WarmupStartedEvent(1));
    }

    public static IEnumerable<object[]> FatalStates()
    {
        foreach (var state in Enum.GetValues<AppState>())
            yield return [state];
    }
}
