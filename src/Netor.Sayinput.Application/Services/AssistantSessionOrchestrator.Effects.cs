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
    private async Task<AssistantTransitionResult> TransitionAndExecuteAsync(
        AssistantCallEvent evt, SessionBinding? expected = null)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 后台收尾可能与停止、重开交错，必须在门闩内核对原绑定。
            if (expected is not null && !ReferenceEquals(expected, _session))
            {
                return AssistantTransitionResult.Ignored;
            }

            return await TransitionUnderGateAsync(evt).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // 与释放副作用串行，避免建连成功与首批事件触发的停采相互覆盖。
    internal async Task<bool> TryAttachInputAsync(IRealtimeConversationSession session, Func<Task> attach)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_session?.Instance, session) ||
                _machine.Current is not (AssistantCallState.Active or AssistantCallState.Interrupting))
            {
                return false;
            }

            await attach().ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    // 过载是宿主在终稿之后交付的本地终结信号，不请求挂断，也不等待 IPC Closed 或读取任务。
    private async Task CloseOverloadedAsync(SessionBinding? source, string sessionId)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (source is null || !ReferenceEquals(_session, source) ||
                !string.Equals(source.Id, sessionId, StringComparison.Ordinal))
            {
                return;
            }

            // 两次裁决不能被 Failed 态重开穿插。HangingUp 收到 CallFailed 已直接释放。
            _logger.LogWarning("[AssistantSession] {SessionId}: {Code}", sessionId, OverloadedCode);
            await TransitionUnderGateAsync(new CallFailed(sessionId, OverloadedCode)).ConfigureAwait(false);
            if (_machine.Current == AssistantCallState.Failed)
            {
                await TransitionUnderGateAsync(new CallClosed(sessionId)).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<AssistantTransitionResult> TransitionUnderGateAsync(AssistantCallEvent evt)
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
            _dispatcher.DeactivateSession(session.Id);
            try
            {
                await session.Instance.DisposeAsync().ConfigureAwait(false);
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

    // 撤权只取消本次工具。未配合取消的异步操作不能堵住后续终稿和过载末帧。
    private async Task HandleToolCallAsync(RealtimeToolCallEvent evt, SessionBinding? source, CancellationToken ct)
    {
        if (source is null || source.BusinessRevoked.IsCancellationRequested ||
            !string.Equals(evt.SessionId, source.Id, StringComparison.Ordinal) ||
            !string.Equals(evt.Call.SessionId, source.Id, StringComparison.Ordinal))
        {
            return;
        }

        using var tools = ct == source.Lifetime
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, source.BusinessRevoked)
            : CancellationTokenSource.CreateLinkedTokenSource(ct, source.Lifetime, source.BusinessRevoked);
        var call = evt.Call;
        var pending = string.Equals(call.Name, _hangUpTool.Descriptor.Name, StringComparison.Ordinal)
            ? new HangUpCall(new AssistantHangUpRequested(source.Id, call.ResponseId, call.CallId))
            : null;
        if (pending is not null && !source.HangUpCalls.TryAdd(pending.Key, pending))
        {
            return;
        }

        try
        {
            await DispatchAndReplyAsync(source, call, pending, tools.Token).WaitAsync(tools.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (tools.IsCancellationRequested)
        {
            // 工具取消不是事件流取消；继续消费已接纳的字幕和终结信号。
        }
        finally
        {
            // 包括回送失败、无回送口及不配合取消的回送；撤权后不再等它完成。
            if (pending is not null)
            {
                source.HangUpCalls.TryRemove(pending.Key, out _);
                pending.ReplyFinished.TrySetResult();
            }
        }
    }

    private bool CanUseTools(SessionBinding source, CancellationToken ct, bool approvedHangUp = false)
    {
        var state = _machine.Current;
        bool allowed = state is AssistantCallState.Active or AssistantCallState.Interrupting ||
            (state == AssistantCallState.HangingUp && approvedHangUp);
        return allowed && ReferenceEquals(source, Volatile.Read(ref _session)) &&
            string.Equals(source.Id, _machine.ActiveSessionId, StringComparison.Ordinal) &&
            !ct.IsCancellationRequested && !source.BusinessRevoked.IsCancellationRequested;
    }

    private async Task DispatchAndReplyAsync(
        SessionBinding source, AssistantToolCall call, HangUpCall? pending, CancellationToken ct)
    {
        var onToolResult = _onToolResult;
        if (!CanUseTools(source, ct))
        {
            return;
        }

        var result = await _dispatcher.DispatchAsync(call, ct).ConfigureAwait(false);
        var mapped = new AssistantToolResult(source.Id, call.ResponseId, call.CallId, result.Success, result.ResultJson, result.Error);
        // 同步信号只登记状态裁决。此处只等裁决释放门闩，不等收尾任务或 Closed。
        bool approved = pending?.Approval is { } approval && (await approval.ConfigureAwait(false)).Accepted;
        if (!CanUseTools(source, ct, approved))
        {
            return;
        }

        try
        {
            if (onToolResult is not null)
            {
                await onToolResult(mapped).ConfigureAwait(false);
            }
            else if (source.Instance is ISupportsToolResult sink)
            {
                await sink.SendToolResultAsync(mapped, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 宿主已撤权或会话已释放，不重试回送。
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] Tool result failed: {Name}, {CallId}", call.Name, call.CallId);
        }
    }

    // HangUpTool 在 DispatchAsync 返回前同步调用此入口。先找到原调用，再让回调立即返回；
    // 只有后台收尾等 ReplyFinished，读取循环才能继续派发结果及消费 Closed。
    private async Task HandleHangUpCoreAsync(AssistantHangUpRequested signal)
    {
        var source = Volatile.Read(ref _session);
        if (source is null || !string.Equals(source.Id, signal.SessionId, StringComparison.Ordinal))
        {
            return;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(source.Lifetime);
        budget.CancelAfter(_hangUpTimeout > TimeSpan.Zero ? _hangUpTimeout : TimeSpan.Zero);
        var ct = budget.Token;
        try
        {
            source.HangUpCalls.TryGetValue(signal, out var pending);
            var approval = TransitionAndExecuteAsync(new HangUpRequested(source.Id), source);
            if (pending is not null)
            {
                pending.Approval ??= approval;
            }

            if (!(await approval.ConfigureAwait(false)).Accepted)
            {
                return;
            }

            if (pending is not null)
            {
                await pending.ReplyFinished.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            // 过载撤权时留给读端排空终稿和本地终结；不再向故障宿主发送关闭帧。
            if (!source.BusinessRevoked.IsCancellationRequested)
            {
                var close = source.Instance.HangUpAsync(ct);
                try
                {
                    await close.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // 宿主可能忽略取消，观察迟到异常但不能延长预算。
                    _ = close.ContinueWith(
                        t => _logger.LogError(t.Exception, "[AssistantSession] Late hang-up failure."),
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    throw;
                }
            }

            // CallClosed 释放原会话时取消 Lifetime；回送、挂断和此处共用同一个计时器。
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (source.Lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogWarning("[AssistantSession] Hang-up deadline reached: {Timeout}", _hangUpTimeout);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] Hang-up failed: {SessionId}", source.Id);
        }

        // 强制收尾不能调用不带代次的 StopAsync，也不等待事件读取任务。
        try
        {
            if (!source.Lifetime.IsCancellationRequested)
            {
                await TransitionAndExecuteAsync(new CallClosed(source.Id), source).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] Forced close failed: {SessionId}", source.Id);
        }
    }
}
