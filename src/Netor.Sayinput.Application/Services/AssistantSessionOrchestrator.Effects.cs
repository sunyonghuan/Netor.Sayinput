using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Services;

/// <summary>
/// 助理会话编排器的副作用执行段（partial）：门闩内「转移 + 副作用」原子段、副作用执行器、
/// 资源释放核心、工具调用路径与挂断收尾私有实现；公开 API 与事件读取循环见主文件。
/// </summary>
public sealed partial class AssistantSessionOrchestrator
{
    /// <summary>门闩内执行「状态机转移 + 逐条副作用」的原子段；Ignored 时无任何副作用。</summary>
    private async Task<AssistantTransitionResult> TransitionAndExecuteAsync(AssistantCallEvent evt)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var result = _machine.Transition(evt);
            if (!result.Accepted)
            {
                _logger.LogTrace("[AssistantSession] 事件 {Event} 被状态机 Ignored（迟到或非法组合）。", evt);
                return result;
            }

            _logger.LogDebug("[AssistantSession] {Previous} → {Next}（{Event}），副作用 {EffectCount} 条。",
                result.Previous, result.Next, evt, result.Effects.Count);
            foreach (var effect in result.Effects)
            {
                await ExecuteEffectAsync(effect).ConfigureAwait(false);
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>副作用执行器（4c 裁定 3）：下行播放归 Provider（步骤 7/8），主程序无播放实体；本轮记日志留接缝。</summary>
    private async Task ExecuteEffectAsync(AssistantCallEffect effect)
    {
        switch (effect)
        {
            case ActivateSessionEffect activate:
                _dispatcher.ActivateSession(activate.SessionId);
                _hangUpTool.Reset();
                // 新会话激活：清空作废集合（旧会话迟到字幕由 SessionId 兜底丢弃）。
                _invalidatedResponses.Clear();
                _invalidatedOrder.Clear();
                break;
            case DeactivateSessionEffect deactivate:
                _dispatcher.DeactivateSession(deactivate.SessionId);
                break;
            case StopInputEffect:
                // 将来只停采集旁路（AssistantUplinkPump.Detach 接线归步骤 9）；下行停播由 Provider 负责，本轮仅记录。
                _logger.LogDebug("[AssistantSession] StopInput：停采集旁路接线归步骤 9，本轮仅记录。");
                break;
            case CancelPendingToolsEffect:
                _logger.LogDebug("[AssistantSession] CancelPendingTools：在途工具由 CTS 控制，本轮仅记录。");
                break;
            case InvalidateResponseEffect invalidate:
                // 作废该回复：加入集合，迟到字幕据此丢弃；下行停播归 Provider（步骤 7/8）。
                // 取舍：InterruptCompleted 不清集合——同回复可能仍有迟到帧，回 Active 后靠 SessionId/新回复自然覆盖。
                if (_invalidatedResponses.TryAdd(invalidate.ResponseId, 0))
                {
                    _invalidatedOrder.Enqueue(invalidate.ResponseId);
                    // 防无界增长：上限 64 条，超出按加入顺序移除最旧（队列仅门闩内访问，实现从简）。
                    while (_invalidatedOrder.Count > 64 && _invalidatedOrder.TryDequeue(out var oldest))
                    {
                        _invalidatedResponses.TryRemove(oldest, out _);
                    }
                }

                _logger.LogDebug("[AssistantSession] InvalidateResponse（{ResponseId}）：已加入作废集合，下行停播归 Provider。",
                    invalidate.ResponseId);
                break;
            case ReleaseResourcesEffect:
                // 释放会话：清空作废集合（写入/清空与作废加入同在门闩内串行）。
                _invalidatedResponses.Clear();
                _invalidatedOrder.Clear();
                await ReleaseCoreAsync().ConfigureAwait(false);
                break;
        }
    }

    /// <summary>
    /// 释放核心（Interlocked 门闩保证恰一次）：取消 CTS（终止读取循环与在途工具）、
    /// await session.DisposeAsync 恰一次并置 null。
    /// </summary>
    private async Task ReleaseCoreAsync()
    {
        if (Interlocked.Exchange(ref _released, 1) != 0)
        {
            return;
        }

        _cts.Cancel();
        var session = Interlocked.Exchange(ref _session, null);
        if (session is not null)
        {
            try
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[AssistantSession] 会话 DisposeAsync 抛出异常，已忽略以完成释放。");
            }
        }

        _logger.LogInformation("[AssistantSession] 会话资源已释放，回到等待唤醒。");

        var onStopped = OnStopped;
        if (onStopped is not null)
        {
            try
            {
                await onStopped().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[AssistantSession] 会话结束通知回调抛出异常，已忽略。");
            }
        }
    }

    /// <summary>
    /// 字幕转发（门闩外，读取循环线程）：无回调只记日志；回调异常只记错误，
    /// 字幕展示失败不得使会话失败或中断事件读取循环。
    /// </summary>
    private async Task DispatchCaptionAsync(AssistantCaption caption)
    {
        var onCaption = OnCaption;
        if (onCaption is null)
        {
            _logger.LogDebug("[AssistantSession] 字幕 {ResponseId}/{TurnId} 无展示接缝，丢弃。", caption.ResponseId, caption.TurnId);
            return;
        }

        try
        {
            await onCaption(caption).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] 字幕 {ResponseId}/{TurnId} 展示回调异常，已忽略。", caption.ResponseId, caption.TurnId);
        }
    }

    /// <summary>
    /// 工具调用路径（门闩外）：交调度器执行（门控 / 去重 / 超时），结果映射回
    /// <see cref="AssistantToolResult"/> 绑定原 SessionId/CallId 后经回调回送；无回调则丢弃并记日志。
    /// </summary>
    private async Task HandleToolCallAsync(RealtimeToolCallEvent evt, CancellationToken ct)
    {
        var call = evt.Call;
        var result = await _dispatcher.DispatchAsync(call, ct).ConfigureAwait(false);
        if (!string.Equals(evt.SessionId, _machine.ActiveSessionId, StringComparison.Ordinal))
        {
            // 过期会话的调用被调度器拒绝；其失败结果也不得回送（AssistantToolResult 文档：会话关闭后不得回送）。
            _logger.LogDebug("[AssistantSession] 丢弃过期会话 {SessionId} 的工具 {Name}（CallId={CallId}）结果。", evt.SessionId, call.Name, call.CallId);
            return;
        }
        var mapped = new AssistantToolResult(evt.SessionId, call.ResponseId, call.CallId, result.Success, result.ResultJson, result.Error);
        if (_onToolResult is null)
        {
            _logger.LogDebug("[AssistantSession] 工具 {Name}（CallId={CallId}）结果无回送接缝，丢弃。", call.Name, call.CallId);
            return;
        }

        try
        {
            await _onToolResult(mapped).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 回送失败不应使会话失败（Provider 回送接缝归步骤 6/7），只记错误。
            _logger.LogError(ex, "[AssistantSession] 工具 {Name}（CallId={CallId}）结果回送回调异常。", call.Name, call.CallId);
        }
    }

    /// <summary>挂断信号消费核心：转移接受后才调 HangUpAsync；Ignored 直接返回不重复关闭。</summary>
    private async Task HandleHangUpCoreAsync(AssistantHangUpRequested signal)
    {
        try
        {
            var result = await TransitionAndExecuteAsync(new HangUpRequested(signal.SessionId)).ConfigureAwait(false);
            if (!result.Accepted)
            {
                return;
            }

            var session = Volatile.Read(ref _session);
            if (session is null)
            {
                await StopAsync().ConfigureAwait(false);
                return;
            }

            _ = HangUpCoreAsync(session, _cts.Token);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] 挂断信号处理异常（SessionId={SessionId}）。", signal.SessionId);
        }
    }

    /// <summary>
    /// 挂断收尾：HangUpAsync 与「等事件循环送达 CallClosed（回 Idle）」共用 hangUpTimeout deadline；
    /// HangUpAsync 在期限内未返回、完成后超时未回 Idle 或异常，均 StopAsync 强制释放。
    /// 取消（会话已释放）视为正常退出。
    /// </summary>
    private async Task HangUpCoreAsync(IRealtimeConversationSession session, CancellationToken ct)
    {
        try
        {
            var deadline = Environment.TickCount64 + (long)_hangUpTimeout.TotalMilliseconds;
            var hangUpTask = session.HangUpAsync(ct);
            var remainingMs = (int)Math.Max(0, deadline - Environment.TickCount64);
            var winner = await Task.WhenAny(hangUpTask, Task.Delay(remainingMs, ct)).ConfigureAwait(false);
            if (winner != hangUpTask)
            {
                // 会话已释放（CTS 取消）：视为正常退出，不再强制停止。
                ct.ThrowIfCancellationRequested();

                // HangUpAsync 超期未返回：不 await 未完成任务，挂 continuation 观察异常只记日志，
                // 避免未观察异常；随后强制停止（StopAsync 幂等，释放时取消 CTS 终止挂起的收尾）。
                _ = hangUpTask.ContinueWith(
                    t => _logger.LogError(t.Exception, "[AssistantSession] 超期未返回的 HangUpAsync 最终抛出异常，已忽略。"),
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                _logger.LogWarning("[AssistantSession] 挂断收尾超过 {Timeout}，强制停止。", _hangUpTimeout);
                await StopAsync().ConfigureAwait(false);
                return;
            }

            // 已完成：await 传播异常（若有），走下方 catch → StopAsync。
            await hangUpTask.ConfigureAwait(false);

            while (_machine.Current != AssistantCallState.Idle && Environment.TickCount64 < deadline)
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
            }

            if (_machine.Current != AssistantCallState.Idle)
            {
                _logger.LogWarning("[AssistantSession] 挂断收尾超过 {Timeout} 未收到 CallClosed，强制停止。", _hangUpTimeout);
                await StopAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 会话已释放（CTS 取消），收尾自然终止。
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] HangUpAsync 异常，强制停止会话。");
            await StopAsync().ConfigureAwait(false);
        }
    }
}