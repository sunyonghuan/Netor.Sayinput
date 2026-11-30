using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.StateMachine;

/// <summary>
/// 纯状态机。不做 I/O，不持有音频队列；非法组合返回 Ignored。
/// Transition 只应由 PipelineHostedService 调用。
/// </summary>
public sealed class AppStateMachine
{
    public const string ColdWakeCue = "正在启动中，加载模型大概需要几秒钟的时间。请在倒计时结束后开始说话。";
    public const string WarmupFailedCue = "模型加载失败，请检查运行环境。";
    public const string EnterReminderCue = "提醒模式，请说";

    public static IReadOnlyList<string> HotWakeCues { get; } = Array.AsReadOnly(new[] { "我来了", "我在" });

    private AppStateSnapshot _current = new();

    public AppStateSnapshot Current => _current;

    public bool PendingSend { get; private set; }

    public bool PendingEnter { get; private set; }

    public SendSource PendingSource { get; private set; } = SendSource.PttRelease;

    public string PendingRequestId { get; private set; } = "";

    public bool ReleasedDuringWarmup { get; private set; }

    public bool CancelledDuringWarmup { get; private set; }

    public bool WokenByNag { get; private set; }

    public long? WarmupToken { get; private set; }

    internal WarmupSource WarmupSourceKind { get; private set; } = WarmupSource.None;

    /// <summary>模型加载已确认失败且已播报过失败提示，之后不再重复播报同一句。</summary>
    private bool _warmupFailureAnnounced;



    public bool PttGate { get; private set; }

    public bool AudioCaptureRunning { get; private set; }

    /// <summary>
    /// 模型常驻开关（FR-PTT-09）。由 PipelineEffectExecutor 在构造时从 PttOptions.KeepModel 同步。
    /// true 时空闲不卸载模型，PTT 按下零预热吞字。
    /// </summary>
    internal bool KeepModelResident { get; set; } = true;

    public TransitionResult Transition(PipelineEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        if (!TransitionTable.Map.TryGetValue(new TransitionKey(_current.Status, evt.GetType()), out var rule))
            return TransitionResult.Ignored;

        var previous = _current.Status;
        var next = rule.NextSelector?.Invoke(this, evt, _current) ?? rule.Next;
        var nextSnapshot = evt.Apply(_current) with { Status = next };
        var effects = rule.Effects?.Invoke(this, evt, nextSnapshot) ?? [];
        if (evt is WarmupCompletedEvent)
        {
            nextSnapshot = nextSnapshot with { IsModelLoaded = true };
            _warmupFailureAnnounced = false;
        }

        if (evt is WarmupFailedEvent || effects.Any(effect => effect is UnloadModelEffect))
        {
            nextSnapshot = nextSnapshot with { IsModelLoaded = false };
        }

        ApplyEpisode(next);
        _current = nextSnapshot;
        return new TransitionResult(true, previous, next, effects, rule.Terminate);

    }

    internal void RememberSend(bool enter, SendSource source, string requestId, bool pending)
    {
        PendingEnter = enter;
        PendingSource = source;
        PendingRequestId = requestId ?? "";
        PendingSend = pending;
    }

    internal void RememberPttSend(bool pending)
    {
        PendingSource = SendSource.PttRelease;
        PendingSend = pending;
    }

    internal void MarkReleasedDuringWarmup() => ReleasedDuringWarmup = true;

    internal void MarkCancelledDuringWarmup() => CancelledDuringWarmup = true;

    internal bool TakeWarmupRelease()
    {
        var released = ReleasedDuringWarmup || CancelledDuringWarmup;
        ReleasedDuringWarmup = false;
        CancelledDuringWarmup = false;
        return released;
    }


    internal void RememberWarmupToken(long token) => WarmupToken = token;

    internal void SetWokenByNag(bool value) => WokenByNag = value;

    internal void SetAudioCaptureRunning(bool value) => AudioCaptureRunning = value;

    internal void MarkWarmupSource(WarmupSource source) => WarmupSourceKind = source;

    /// <summary>首次失败返回 true 并记下已播报，之后连续失败返回 false，避免重复播报。</summary>
    internal bool TakeWarmupFailureAnnouncement()
    {
        if (_warmupFailureAnnounced)
        {
            return false;
        }

        _warmupFailureAnnounced = true;
        return true;
    }



    internal string NextWakeCue(bool modelLoaded)
    {
        if (!modelLoaded)
            return ColdWakeCue;

        return HotWakeCues[Random.Shared.Next(HotWakeCues.Count)];
    }

    internal PipelineEffect[] InjectionEffects() =>
        [new RunInjectionEffect(PendingEnter, PendingRequestId, PendingSource)];

    internal PipelineEffect[] NagUnloadEffects(PipelineEvent evt)
    {
        var woken = WokenByNag || evt is NagFinishedEvent finished && finished.WokenByNag;
        return woken ? [IdleAudioEffect()] : [];
    }

    internal PipelineEffect IdleAudioEffect() => KeepModelResident ? new StandbyAudioEffect() : new UnloadModelEffect();

    private void ApplyEpisode(AppState next)
    {
        if (next == AppState.Listening)
            PttGate = true;

        if (next is AppState.Bootstrapping or AppState.Degraded or AppState.Sleeping or AppState.Warming
            or AppState.Stopping or AppState.Faulted)
            PttGate = false;

        if (next is AppState.Degraded or AppState.Stopping or AppState.Faulted)
            AudioCaptureRunning = false;

        if (next is AppState.Sleeping or AppState.Degraded or AppState.Stopping or AppState.Faulted)
        {
            PendingSend = false;
            ReleasedDuringWarmup = false;
            CancelledDuringWarmup = false;
            WokenByNag = false;
        }

        if (next == AppState.Polishing)
            PendingSend = false;
    }
}
