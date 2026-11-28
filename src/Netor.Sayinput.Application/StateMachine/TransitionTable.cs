using System.Collections.Frozen;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.StateMachine;

internal readonly record struct TransitionKey(AppState From, Type EventType);

internal sealed class TransitionRule
{
    public required AppState Next { get; init; }

    public bool Terminate { get; init; }

    public Func<AppStateMachine, PipelineEvent, AppStateSnapshot, PipelineEffect[]>? Effects { get; init; }

    public static TransitionRule To(
        AppState next,
        Func<AppStateMachine, PipelineEvent, AppStateSnapshot, PipelineEffect[]>? effects = null,
        bool terminate = false) =>
        new() { Next = next, Effects = effects, Terminate = terminate };
}

/// <summary>03 §3.3 的显式转移表。未登记组合由状态机返回 Ignored。</summary>
internal static class TransitionTable
{
    private static readonly PipelineEffect[] None = [];

    public static FrozenDictionary<TransitionKey, TransitionRule> Map { get; } = Build();

    private static FrozenDictionary<TransitionKey, TransitionRule> Build()
    {
        var map = new Dictionary<TransitionKey, TransitionRule>();

        void Add(AppState from, Type eventType, TransitionRule rule) =>
            map.Add(new TransitionKey(from, eventType), rule);

        Add(AppState.Bootstrapping, typeof(RuntimeCheckPassedEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, _, _) =>
            {
                machine.SetAudioCaptureRunning(true);
                return [new StartAudioCaptureEffect()];
            }));
        Add(AppState.Bootstrapping, typeof(RuntimeCheckFailedEvent), TransitionRule.To(
            AppState.Degraded,
            static (_, _, snapshot) => [new BroadcastSnapshotEffect(snapshot)]));

        Add(AppState.Degraded, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));

        Add(AppState.Sleeping, typeof(PttPressedEvent), TransitionRule.To(
            AppState.Warming,
            static (_, _, _) => [new StartWarmupEffect()]));
        Add(AppState.Sleeping, typeof(WakeWordDetectedEvent), TransitionRule.To(
            AppState.Warming,
            static (machine, evt, _) =>
            {
                var wake = (WakeWordDetectedEvent)evt;
                return
                [
                    new StartWarmupEffect(),
                    new SpeakEffect(machine.NextWakeCue(wake.ModelLoaded), CuePriority.Normal),
                ];
            }));
        Add(AppState.Sleeping, typeof(NagStartedEvent), TransitionRule.To(
            AppState.NagListening,
            static (machine, _, snapshot) =>
            {
                machine.SetWokenByNag(true);
                return [new BroadcastSnapshotEffect(snapshot)];
            }));
        Add(AppState.Sleeping, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));
        Add(AppState.Sleeping, typeof(WarningRaisedEvent), TransitionRule.To(AppState.Sleeping));

        Add(AppState.Warming, typeof(WarmupCompletedEvent), TransitionRule.To(
            AppState.Listening,
            static (_, _, _) => [new OpenPttGateEffect(true)]));
        Add(AppState.Warming, typeof(WarmupFailedEvent), TransitionRule.To(
            AppState.Sleeping,
            static (_, _, _) => [new SpeakEffect(AppStateMachine.WarmupFailedCue, CuePriority.Normal)]));
        Add(AppState.Warming, typeof(PttReleasedEvent), TransitionRule.To(
            AppState.Warming,
            static (machine, _, _) =>
            {
                machine.MarkReleasedDuringWarmup();
                return None;
            }));
        Add(AppState.Warming, typeof(SegmentReadyEvent), TransitionRule.To(AppState.Warming));
        Add(AppState.Warming, typeof(PttCancelledEvent), TransitionRule.To(
            AppState.Warming,
            static (machine, _, _) =>
            {
                machine.MarkCancelledDuringWarmup();
                return None;
            }));
        Add(AppState.Warming, typeof(WarmupStartedEvent), TransitionRule.To(
            AppState.Warming,
            static (machine, evt, _) =>
            {
                machine.RememberWarmupToken(((WarmupStartedEvent)evt).Token);
                return None;
            }));
        Add(AppState.Warming, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));
        Add(AppState.Warming, typeof(WarningRaisedEvent), TransitionRule.To(AppState.Warming));

        Add(AppState.Listening, typeof(SegmentReadyEvent), TransitionRule.To(
            AppState.Transcribing,
            static (_, evt, _) => [new SubmitTranscriptionEffect(((SegmentReadyEvent)evt).Segment)]));
        Add(AppState.Listening, typeof(SendRequestedEvent), TransitionRule.To(
            AppState.Polishing,
            static (machine, evt, _) =>
            {
                var send = (SendRequestedEvent)evt;
                machine.RememberSend(send.Enter, send.Source, send.RequestId, pending: false);
                return [new RunPolishEffect(PolishMode.Light)];
            }));
        Add(AppState.Listening, typeof(PttReleasedEvent), TransitionRule.To(
            AppState.Polishing,
            static (machine, _, _) =>
            {
                machine.RememberPttSend(pending: false);
                return [new RunPolishEffect(PolishMode.Light)];
            }));
        Add(AppState.Listening, typeof(PttCancelledEvent), TransitionRule.To(
            AppState.Polishing,
            static (machine, _, _) =>
            {
                machine.RememberPttSend(pending: false);
                return [new RunPolishEffect(PolishMode.Light)];
            }));
        Add(AppState.Listening, typeof(EnterReminderEvent), TransitionRule.To(
            AppState.Reminding,
            static (_, _, _) =>
            [
                new ClearBufferEffect(),
                new SpeakEffect(AppStateMachine.EnterReminderCue, CuePriority.Normal),
            ]));
        Add(AppState.Listening, typeof(IdleTimeoutEvent), TransitionRule.To(
            AppState.Sleeping,
            static (_, _, _) => [new ClearBufferEffect(), new UnloadModelEffect()]));
        Add(AppState.Listening, typeof(NagStartedEvent), TransitionRule.To(
            AppState.NagListening,
            static (machine, _, snapshot) =>
            {
                machine.SetWokenByNag(false);
                return [new BroadcastSnapshotEffect(snapshot)];
            }));
        Add(AppState.Listening, typeof(PttPressedEvent), TransitionRule.To(AppState.Listening));
        Add(AppState.Listening, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));
        Add(AppState.Listening, typeof(WarningRaisedEvent), TransitionRule.To(AppState.Listening));

        Add(AppState.Transcribing, typeof(TranscriptionSucceededEvent), TransitionRule.To(
            AppState.Listening,
            static (_, _, snapshot) => [new BroadcastSnapshotEffect(snapshot)]));
        Add(AppState.Transcribing, typeof(TranscriptionFailedEvent), TransitionRule.To(
            AppState.Listening,
            static (_, _, snapshot) => [new BroadcastSnapshotEffect(snapshot)]));
        Add(AppState.Transcribing, typeof(SegmentReadyEvent), TransitionRule.To(AppState.Transcribing));
        Add(AppState.Transcribing, typeof(PttReleasedEvent), TransitionRule.To(
            AppState.Transcribing,
            static (machine, _, _) =>
            {
                machine.RememberPttSend(pending: true);
                return None;
            }));
        Add(AppState.Transcribing, typeof(SendRequestedEvent), TransitionRule.To(
            AppState.Transcribing,
            static (machine, evt, _) =>
            {
                var send = (SendRequestedEvent)evt;
                machine.RememberSend(send.Enter, send.Source, send.RequestId, pending: true);
                return None;
            }));
        Add(AppState.Transcribing, typeof(PttCancelledEvent), TransitionRule.To(
            AppState.Transcribing,
            static (machine, _, _) =>
            {
                machine.RememberPttSend(pending: true);
                return None;
            }));
        Add(AppState.Transcribing, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));
        Add(AppState.Transcribing, typeof(WarningRaisedEvent), TransitionRule.To(AppState.Transcribing));
        Add(AppState.Transcribing, typeof(NagUtteranceEvent), TransitionRule.To(
            AppState.NagListening,
            static (_, _, snapshot) => [new BroadcastSnapshotEffect(snapshot)]));

        Add(AppState.Polishing, typeof(PolishCompletedEvent), TransitionRule.To(
            AppState.Injecting,
            static (machine, _, _) => machine.InjectionEffects()));
        Add(AppState.Polishing, typeof(PolishFailedEvent), TransitionRule.To(
            AppState.Injecting,
            static (machine, _, _) => machine.InjectionEffects()));
        Add(AppState.Polishing, typeof(SegmentReadyEvent), TransitionRule.To(AppState.Polishing));
        Add(AppState.Polishing, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));
        Add(AppState.Polishing, typeof(WarningRaisedEvent), TransitionRule.To(AppState.Polishing));

        Add(AppState.Injecting, typeof(InjectSucceededEvent), TransitionRule.To(
            AppState.Listening,
            static (_, _, _) => [new SaveAudioEffect(), new ClearBufferEffect()]));
        Add(AppState.Injecting, typeof(InjectCopiedForManualPasteEvent), TransitionRule.To(
            AppState.Listening,
            static (_, _, snapshot) => [new BroadcastSnapshotEffect(snapshot)]));
        Add(AppState.Injecting, typeof(InjectFailedEvent), TransitionRule.To(
            AppState.Listening,
            static (_, _, snapshot) => [new BroadcastSnapshotEffect(snapshot)]));
        Add(AppState.Injecting, typeof(WarningRaisedEvent), TransitionRule.To(AppState.Injecting));
        Add(AppState.Injecting, typeof(SegmentReadyEvent), TransitionRule.To(AppState.Injecting));
        Add(AppState.Injecting, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));

        Add(AppState.Reminding, typeof(SegmentReadyEvent), TransitionRule.To(
            AppState.Transcribing,
            static (_, evt, _) => [new SubmitTranscriptionEffect(((SegmentReadyEvent)evt).Segment)]));
        Add(AppState.Reminding, typeof(SendRequestedEvent), TransitionRule.To(
            AppState.Polishing,
            static (machine, evt, _) =>
            {
                var send = (SendRequestedEvent)evt;
                machine.RememberSend(send.Enter, send.Source, send.RequestId, pending: false);
                return [new RunPolishEffect(PolishMode.Light)];
            }));
        Add(AppState.Reminding, typeof(ExitToDictationEvent), TransitionRule.To(
            AppState.Listening,
            static (_, _, snapshot) => [new BroadcastSnapshotEffect(snapshot)]));
        Add(AppState.Reminding, typeof(IdleTimeoutEvent), TransitionRule.To(
            AppState.Sleeping,
            static (_, _, _) => [new UnloadModelEffect()]));
        Add(AppState.Reminding, typeof(NagStartedEvent), TransitionRule.To(
            AppState.NagListening,
            static (machine, _, snapshot) =>
            {
                machine.SetWokenByNag(false);
                return [new BroadcastSnapshotEffect(snapshot)];
            }));
        Add(AppState.Reminding, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));
        Add(AppState.Reminding, typeof(WarningRaisedEvent), TransitionRule.To(AppState.Reminding));

        Add(AppState.NagListening, typeof(SegmentReadyEvent), TransitionRule.To(
            AppState.Transcribing,
            static (_, evt, _) => [new SubmitTranscriptionEffect(((SegmentReadyEvent)evt).Segment)]));
        Add(AppState.NagListening, typeof(NagAcknowledgedEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, evt, _) => machine.NagUnloadEffects(evt)));
        Add(AppState.NagListening, typeof(NagFinishedEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, evt, _) => machine.NagUnloadEffects(evt)));
        Add(AppState.NagListening, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));
        Add(AppState.NagListening, typeof(WarningRaisedEvent), TransitionRule.To(AppState.NagListening));

        Add(AppState.Stopping, typeof(ShutdownCompletedEvent), TransitionRule.To(
            AppState.Stopping,
            terminate: true));

        foreach (var state in Enum.GetValues<AppState>())
        {
            Add(state, typeof(FatalErrorEvent), TransitionRule.To(
                AppState.Faulted,
                static (_, evt, _) => [new WriteDumpEffect(((FatalErrorEvent)evt).Error)]));
        }

        return map.ToFrozenDictionary();
    }
}
