using Microsoft.Extensions.Logging;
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
/// 重置只写一个 long 时间戳（<see cref="Interlocked"/>），触发挂断走既有 <see cref="HandleHangUpRequested"/>，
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

    private IUserSpeechActivity? _speechActivity;
    private TimeSpan _idleTimeout = TimeSpan.FromSeconds(30);
    private long _lastActivityTick;
    private int _idleTimerRunning;

    /// <summary>
    /// 配置空闲自动挂断：idleTimeout 为连续空闲时限，speechActivity 为用户语音活动信号源（可为 null，只靠回复事件重置）。
    /// 必须在会话启动前调用；重复调用先解绑旧信号源。
    /// </summary>
    public void ConfigureIdleHangUp(TimeSpan idleTimeout, IUserSpeechActivity? speechActivity)
    {
        if (Volatile.Read(ref _idleTimerRunning) != 0)
        {
            throw new InvalidOperationException("会话进行中不能重新配置空闲挂断。");
        }

        if (_speechActivity is not null)
        {
            _speechActivity.SpeechDetected -= OnUserSpeechDetected;
        }

        // 调用方负责按配置区间夹取；这里只拒绝非正值，避免 0 秒立即挂断。
        _idleTimeout = idleTimeout > TimeSpan.Zero ? idleTimeout : TimeSpan.FromSeconds(30);
        _speechActivity = speechActivity;
        if (_speechActivity is not null)
        {
            _speechActivity.SpeechDetected += OnUserSpeechDetected;
        }
    }

    private void OnUserSpeechDetected() => ResetIdleTimer();

    /// <summary>重置空闲计时（非阻塞，任意线程可调）。</summary>
    private void ResetIdleTimer()
    {
        Interlocked.Exchange(ref _lastActivityTick, Environment.TickCount64);
    }

    /// <summary>
    /// 启动空闲计时循环（线程池）：每 500ms 检查一次，连续空闲超时且会话仍在进行则触发挂断。
    /// 循环在会话释放（CTS 取消）时退出。
    /// </summary>
    private void StartIdleTimer()
    {
        if (Interlocked.Exchange(ref _idleTimerRunning, 1) != 0)
        {
            return;
        }

        ResetIdleTimer();
        var token = _cts.Token;
        _ = Task.Run(() => IdleLoopAsync(token), CancellationToken.None);
    }

    private async Task IdleLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(IdleTimerIntervalMs));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (Interlocked.Read(ref _lastActivityTick) + (long)_idleTimeout.TotalMilliseconds > Environment.TickCount64)
                {
                    continue;
                }

                var sessionId = _machine.ActiveSessionId;
                if (_machine.Current is not (AssistantCallState.Active or AssistantCallState.Interrupting) || sessionId is null)
                {
                    continue;
                }

                _logger.LogInformation(
                    "[AssistantSession] 会话 {SessionId} 连续 {Seconds} 秒无用户语音且模型未回复，空闲自动挂断。",
                    sessionId, (int)_idleTimeout.TotalSeconds);
                HandleHangUpRequested(new AssistantHangUpRequested(sessionId, IdleHangUpResponseId, IdleHangUpCallId));
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // 会话释放（CTS 取消）：计时循环正常退出。
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] 空闲计时循环异常退出。");
        }
        finally
        {
            Interlocked.Exchange(ref _idleTimerRunning, 0);
        }
    }
}
