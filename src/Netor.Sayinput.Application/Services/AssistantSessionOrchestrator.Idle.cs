using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Realtime;
using Netor.Sayinput.Application.Tools;

namespace Netor.Sayinput.Application.Services;

/// <summary>
/// 助理会话编排器的空闲挂断段（partial，闭环修正 B）：会话建立后开始计时，
/// 收到用户语音活动（<see cref="IUserSpeechActivity"/>）或模型回复事件（字幕 / ResponseDone）时重置，
/// 连续 <c>IdleHangUpSeconds</c> 秒未重置则按 <c>hang_up</c> 同一路径挂断并记 Information 日志。
/// </summary>
/// <remarks>
/// <para>计时由 <see cref="PeriodicTimer"/> 在线程池上驱动，不占 UI 线程与音频采集线程（AGENTS.md 硬约束 4）；
/// 重置只写一个 long 时间戳（<see cref="Interlocked"/>），触发挂断前在门闩内复核原绑定与空闲时长，
/// 复用状态机与收尾逻辑，不新增状态。</para>
/// <para>重置信号取舍：realtime 协议没有「用户正在说话」事件，用户侧只靠本地 VAD；模型侧用字幕与 ResponseDone。
/// 下行音频事件不重置——它只在模型回复期间出现，而回复期间本就有字幕 / ResponseDone。</para>
/// <para>只对状态为 Active / Interrupting 的会话计时；Connecting 态由建连超时兜底，HangingUp 已在收尾。</para>
/// </remarks>
public sealed partial class AssistantSessionOrchestrator
{
    private const int IdleTimerIntervalMs = 500;
    // 空闲挂断没有工具调用上下文，凭据用固定占位值区分于 hang_up 工具触发。
    internal const string IdleHangUpResponseId = "idle-timeout";
    internal const string IdleHangUpCallId = "idle-timeout";

    private IdleSettings _idleSettings = new(TimeSpan.FromSeconds(30), null);

    /// <summary>配置下一次会话的空闲时限和语音源。Failed 可立即重试，无需等旧循环退出。</summary>
    public void ConfigureIdleHangUp(TimeSpan idleTimeout, IUserSpeechActivity? speechActivity)
    {
        if (_machine.Current is AssistantCallState.Connecting or AssistantCallState.Active or AssistantCallState.Interrupting)
        {
            throw new InvalidOperationException("会话进行中不能重新配置空闲挂断。");
        }

        var timeout = idleTimeout > TimeSpan.Zero ? idleTimeout : TimeSpan.FromSeconds(30);
        Volatile.Write(ref _idleSettings, new IdleSettings(timeout, speechActivity));
    }

    // 每个绑定只在 CallConnected 被接受后启动一次。首次 await 前完成重置和订阅。
    private async Task IdleLoopAsync(SessionBinding binding)
    {
        var clock = binding.Idle;
        var speech = clock.SpeechActivity;
        var ct = binding.Lifetime;
        try
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            clock.Reset();
            if (speech is not null)
            {
                speech.SpeechDetected += clock.Reset;
            }

            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(IdleTimerIntervalMs));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!ReferenceEquals(binding, Volatile.Read(ref _session)) ||
                    _machine.Current is not (AssistantCallState.Active or AssistantCallState.Interrupting))
                {
                    return;
                }

                if (clock.HasExpired)
                {
                    _logger.LogDebug(
                        "[AssistantSession] 会话 {SessionId} 空闲达到 {Seconds} 秒，候选超时、待审批。",
                        binding.Id, clock.Timeout.TotalSeconds);

                    // 等门闩期间可能又有活动；审批未通过时继续本代计时。
                    var signal = new AssistantHangUpRequested(binding.Id, IdleHangUpResponseId, IdleHangUpCallId);
                    await HandleHangUpCoreAsync(binding, signal, fromIdle: true).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 会话释放，计时循环正常退出。
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] 空闲计时循环异常退出。");
        }
        finally
        {
            // 即使下一代复用语音源，本代委托也只指向本代时钟。
            if (speech is not null)
            {
                speech.SpeechDetected -= clock.Reset;
            }
        }
    }

    private async Task<AssistantTransitionResult> ApproveIdleHangUpAsync(SessionBinding binding)
    {
        AssistantTransitionResult result;
        await _gate.WaitAsync(binding.Lifetime).ConfigureAwait(false);
        try
        {
            // 同一个 SessionId 也可能已重开，必须在状态转移所在的临界区核对绑定。
            if (!ReferenceEquals(binding, _session) || binding.Lifetime.IsCancellationRequested ||
                _machine.Current is not (AssistantCallState.Active or AssistantCallState.Interrupting) ||
                !binding.Idle.HasExpired)
            {
                return AssistantTransitionResult.Ignored;
            }

            result = await TransitionUnderGateAsync(new HangUpRequested(binding.Id)).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        if (result.Accepted)
        {
            _logger.LogInformation(
                "[AssistantSession] 会话 {SessionId} 连续 {Seconds} 秒无用户语音且模型未回复，空闲自动挂断。",
                binding.Id, (int)binding.Idle.Timeout.TotalSeconds);
        }

        return result;
    }

    private sealed record IdleSettings(TimeSpan Timeout, IUserSpeechActivity? SpeechActivity);

    private sealed class IdleClock(IdleSettings settings)
    {
        private long _lastActivityTick;

        public TimeSpan Timeout => settings.Timeout;
        public IUserSpeechActivity? SpeechActivity => settings.SpeechActivity;
        public bool HasExpired => Environment.TickCount64 - Interlocked.Read(ref _lastActivityTick) >= Timeout.TotalMilliseconds;

        public void Reset() => Interlocked.Exchange(ref _lastActivityTick, Environment.TickCount64);
    }
}
