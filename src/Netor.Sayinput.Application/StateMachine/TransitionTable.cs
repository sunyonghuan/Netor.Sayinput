using System.Collections.Frozen;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.StateMachine;

internal readonly record struct TransitionKey(AppState From, Type EventType);

internal sealed class TransitionRule
{
    public AppState Next { get; init; }


    public Func<AppStateMachine, PipelineEvent, AppStateSnapshot, AppState>? NextSelector { get; init; }

    public bool Terminate { get; init; }

    public Func<AppStateMachine, PipelineEvent, AppStateSnapshot, PipelineEffect[]>? Effects { get; init; }

    public static TransitionRule To(
        AppState next,
        Func<AppStateMachine, PipelineEvent, AppStateSnapshot, PipelineEffect[]>? effects = null,
        bool terminate = false) =>
        new() { Next = next, Effects = effects, Terminate = terminate };

    public static TransitionRule ToDynamic(
        Func<AppStateMachine, PipelineEvent, AppStateSnapshot, AppState> selector,
        Func<AppStateMachine, PipelineEvent, AppStateSnapshot, PipelineEffect[]>? effects = null,
        bool terminate = false) =>
        new() { NextSelector = selector, Effects = effects, Terminate = terminate };
}


/// <summary>03 §3.3 的显式转移表。未登记组合由状态机返回 Ignored。</summary>
internal static class TransitionTable
{

    /// <summary>助理模式启动就绪提示：唤醒由实时会话接管，不走听写预热。</summary>
    public const string AssistantReadyCue = "助理模式已就绪，可以说唤醒词了。";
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

        // 故障态以前没有任何出边：一旦落到 Faulted，QuitRequestedEvent 被 Ignored，
        // 托盘「退出」、命令词「退出」全部失效，用户只能杀进程。收尾必须永远可达。
        Add(AppState.Faulted, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));

        // 启动自检期间也可能要退出（缺件提示窗口上点退出）：此时采集尚未启动，
        // BeginShutdownEffect 内部对 IsRunning 已做判空，直接走收尾是安全的。
        Add(AppState.Bootstrapping, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));

        Add(AppState.Sleeping, typeof(WarmupRequestedEvent), TransitionRule.To(
            AppState.Warming,
            static (machine, _, _) =>
            {
                machine.MarkWarmupSource(WarmupSource.Startup);
                return [new StartWarmupEffect()];
            }));
        Add(AppState.Sleeping, typeof(PttPressedEvent), TransitionRule.ToDynamic(
            static (_, _, snapshot) => snapshot.IsModelLoaded ? AppState.Listening : AppState.Warming,
            static (machine, _, snapshot) =>
            {
                machine.MarkWarmupSource(WarmupSource.Ptt);
                // 03 §6.1：按下先判活采集流，未跑则启动（StartCaptureAsync 内部幂等）。
                // 采集假死修复后 IsRunning 反映真实状态，此处可自愈重启。
                machine.SetAudioCaptureRunning(true);
                return snapshot.IsModelLoaded
                    ? [new StartAudioCaptureEffect(), new OpenPttGateEffect(true)]
                    : [new StartAudioCaptureEffect(), new StartWarmupEffect()];
            }));
        Add(AppState.Sleeping, typeof(WakeWordDetectedEvent), TransitionRule.To(
            AppState.Warming,
            static (machine, evt, _) =>
            {
                var wake = (WakeWordDetectedEvent)evt;
                machine.MarkWarmupSource(WarmupSource.Wake);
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

        Add(AppState.Warming, typeof(WarmupCompletedEvent), TransitionRule.ToDynamic(
            static (machine, _, _) => machine.WarmupSourceKind switch
            {
                WarmupSource.Ptt => AppState.Listening,
                WarmupSource.Wake => AppState.Listening,
                _ => AppState.Sleeping,
            },
            static (machine, _, _) => machine.WarmupSourceKind switch
            {
                // PTT 源：开闸前判活采集流（幂等），避免采集假死后无音频流入卡「正在说话」。
                WarmupSource.Ptt => new PipelineEffect[] { new StartAudioCaptureEffect(), new OpenPttGateEffect(true) },
                // 唤醒路径已经在 WakeWordDetectedEvent 中播放“我来了/我在”。
                // 预热完成后打开采集门控，等待用户继续讲话。
                WarmupSource.Wake => new PipelineEffect[] { new StartAudioCaptureEffect(), new OpenPttGateEffect(true) },
                // Startup 源：启动预热完成补播报，复用唤醒路径既有文案，不新增文案。
                WarmupSource.Startup => new PipelineEffect[] { new SpeakEffect("模型加载完成，可以开始说话了。", CuePriority.Normal) },
                _ => Array.Empty<PipelineEffect>(),
            }));
        // 助理模式启动：跳过听写预热，但就绪提示音不能省——用户靠它判断「可以喊唤醒词了」。
        // 文案按助理模式说明，不宣称本地模型已加载。
        Add(AppState.Warming, typeof(WarmupSkippedEvent), TransitionRule.To(AppState.Sleeping,
            static (_, _, _) => [new SpeakEffect(AssistantReadyCue, CuePriority.Normal)]));

        Add(AppState.Warming, typeof(WarmupFailedEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, _, _) => machine.TakeWarmupFailureAnnouncement()
                ? [new SpeakEffect(AppStateMachine.WarmupFailedCue, CuePriority.Normal)]
                : []));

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
        Add(AppState.Listening, typeof(SessionCancelledEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, _, _) => [new ClearBufferEffect(), new OpenPttGateEffect(false), machine.IdleAudioEffect()]));
        Add(AppState.Listening, typeof(IdleTimeoutEvent), TransitionRule.To(
            AppState.Sleeping,
            // FR-PTT-09：KeepModel=true（默认）模型常驻，空闲只清缓冲不卸载；false 时才卸载。
            static (machine, _, _) => [new ClearBufferEffect(), machine.IdleAudioEffect()]));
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
        Add(AppState.Transcribing, typeof(SessionCancelledEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, _, _) => [new ClearBufferEffect(), new OpenPttGateEffect(false), machine.IdleAudioEffect()]));
        Add(AppState.Transcribing, typeof(IdleTimeoutEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, _, _) => [new ClearBufferEffect(), new OpenPttGateEffect(false), machine.IdleAudioEffect()]));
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
        Add(AppState.Polishing, typeof(SessionCancelledEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, _, _) => [new ClearBufferEffect(), new OpenPttGateEffect(false), machine.IdleAudioEffect()]));
        Add(AppState.Polishing, typeof(IdleTimeoutEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, _, _) => [new ClearBufferEffect(), new OpenPttGateEffect(false), machine.IdleAudioEffect()]));
        Add(AppState.Polishing, typeof(SegmentReadyEvent), TransitionRule.To(AppState.Polishing));
        Add(AppState.Polishing, typeof(QuitRequestedEvent), TransitionRule.To(
            AppState.Stopping,
            static (_, _, _) => [new BeginShutdownEffect()]));
        Add(AppState.Polishing, typeof(WarningRaisedEvent), TransitionRule.To(AppState.Polishing));

        Add(AppState.Injecting, typeof(InjectSucceededEvent), TransitionRule.ToDynamic(
            static (machine, _, _) => machine.PendingSource is SendSource.PttRelease or SendSource.VoiceCommand ? AppState.Sleeping : AppState.Listening,
            static (machine, _, _) => machine.PendingSource == SendSource.VoiceCommand
                ? [new SaveAudioEffect(), new ClearBufferEffect(), machine.IdleAudioEffect()]
                : [new SaveAudioEffect(), new ClearBufferEffect()]));
        Add(AppState.Injecting, typeof(InjectCopiedForManualPasteEvent), TransitionRule.ToDynamic(
            static (machine, _, _) => machine.PendingSource is SendSource.PttRelease or SendSource.VoiceCommand ? AppState.Sleeping : AppState.Listening,
            static (machine, _, snapshot) => machine.PendingSource == SendSource.VoiceCommand
                ? [new BroadcastSnapshotEffect(snapshot), machine.IdleAudioEffect()]
                : [new BroadcastSnapshotEffect(snapshot)]));
        Add(AppState.Injecting, typeof(InjectFailedEvent), TransitionRule.ToDynamic(
            static (machine, _, _) => machine.PendingSource is SendSource.PttRelease or SendSource.VoiceCommand ? AppState.Sleeping : AppState.Listening,
            static (machine, _, snapshot) => machine.PendingSource == SendSource.VoiceCommand
                ? [new BroadcastSnapshotEffect(snapshot), machine.IdleAudioEffect()]
                : [new BroadcastSnapshotEffect(snapshot)]));
        Add(AppState.Injecting, typeof(IdleTimeoutEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, _, _) => [new ClearBufferEffect(), new OpenPttGateEffect(false), machine.IdleAudioEffect()]));
        Add(AppState.Injecting, typeof(WarningRaisedEvent), TransitionRule.To(AppState.Injecting));
        Add(AppState.Injecting, typeof(SessionCancelledEvent), TransitionRule.To(
            AppState.Sleeping,
            static (machine, _, _) => [new ClearBufferEffect(), new OpenPttGateEffect(false), machine.IdleAudioEffect()]));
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
            static (machine, _, _) => [machine.IdleAudioEffect()]));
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
