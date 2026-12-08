using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Services;

/// <summary>
/// 助理会话编排器骨架（4c 裁定 1）：组合 <see cref="AssistantCallStateMachine"/>、
/// <see cref="AiToolDispatcher"/> 与 <see cref="HangUpTool"/>，把 Domain 实时事件映射为
/// 助理会话事件并逐条执行转移副作用；不直接改听写主循环（PipelineHostedService / TransitionTable）。
/// 下行播放归 Provider（步骤 7/8），主程序无播放实体；字幕展示与工具结果回送的实体接缝留待步骤 6/9，本轮只留接缝与日志。
/// </summary>
/// <remarks>
/// 线程模型：<see cref="HandleRealtimeEventAsync"/> 由事件读取循环串行调用；
/// <see cref="HandleHangUpRequested"/> 可能来自工具回调线程。状态机要求单写者，
/// 所有 machine.Transition + 副作用执行段用 <see cref="SemaphoreSlim"/>(1,1) 串行化（await 内持有）。
/// 工具调度在门闩之外执行：工具事件不产生状态转移，调度器自身线程安全且带会话门控；
/// 若在门闩内等待工具完成，hang_up 结束信号回调将与本编排器抢锁形成死锁。
/// 不使用反射，兼容 Native AOT。
/// </remarks>
public sealed class AssistantSessionOrchestrator : IAsyncDisposable
{
    private readonly AssistantCallStateMachine _machine;
    private readonly AiToolDispatcher _dispatcher;
    private readonly HangUpTool _hangUpTool;
    private readonly Func<AssistantToolResult, Task>? _onToolResult;
    private readonly TimeSpan _hangUpTimeout;
    private readonly ILogger<AssistantSessionOrchestrator> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IRealtimeConversationSession? _session;
    private CancellationTokenSource _cts = new();
    private Task? _readLoop;
    private int _released;
    private int _stopped;
    private long _mediaEventCount;
    private long _droppedCaptionCount;
    // 作废回复集合：读取在事件读取循环（门闩外），写入/清空均在门闩内副作用执行段，
    // 用 ConcurrentDictionary 保证并发读安全；顺序队列仅门闩内访问，无需额外锁。
    private readonly ConcurrentDictionary<string, byte> _invalidatedResponses = new(StringComparer.Ordinal);
    private readonly Queue<string> _invalidatedOrder = new();

    /// <summary>
    /// 构造编排器。onToolResult 为工具结果回送接缝（步骤 6/7 接入），null 时丢弃并记日志；
    /// hangUpTimeout 为挂断收尾等待 CallClosed 的超时，null 时默认 6 秒（对齐协议收尾）；
    /// logger 为 null 时用 NullLogger。激活会话时联动 <see cref="HangUpTool.Reset"/>。
    /// </summary>
    public AssistantSessionOrchestrator(
        AssistantCallStateMachine machine,
        AiToolDispatcher dispatcher,
        HangUpTool hangUpTool,
        Func<AssistantToolResult, Task>? onToolResult = null,
        TimeSpan? hangUpTimeout = null,
        ILogger<AssistantSessionOrchestrator>? logger = null)
    {
        _machine = machine;
        _dispatcher = dispatcher;
        _hangUpTool = hangUpTool;
        _onToolResult = onToolResult;
        _hangUpTimeout = hangUpTimeout ?? TimeSpan.FromSeconds(6);
        _logger = logger ?? NullLogger<AssistantSessionOrchestrator>.Instance;
    }

    /// <summary>当前连接状态（只读转发状态机快照，跨线程可见性由调用方自行保证）。</summary>
    public AssistantCallState State => _machine.Current;

    /// <summary>累计丢弃的迟到字幕条数（回复已作废或跨会话），供测试观测。</summary>
    public long DroppedCaptionCount => Interlocked.Read(ref _droppedCaptionCount);

    /// <summary>
    /// 启动助理会话：仅 Idle / Failed 可启动（否则返回 false）；CallStartRequested 接受后执行激活副作用，
    /// await 会话建连，成功后 CallConnected 并启动事件读取循环。
    /// 建连抛异常 → CallFailed 并返回 false（资源留待收尾事件或 StopAsync 释放）。
    /// </summary>
    public async Task<bool> StartAssistantAsync(
        string sessionId, RealtimeSessionOptions options, IRealtimeConversationSession session, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(session);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_machine.Current is not (AssistantCallState.Idle or AssistantCallState.Failed))
            {
                _logger.LogDebug("[AssistantSession] 启动被拒绝：当前状态 {State} 不允许启动。", _machine.Current);
                return false;
            }

            var start = _machine.Transition(new CallStartRequested(sessionId));
            if (!start.Accepted)
            {
                return false;
            }

            // 新会话代次：归零释放/停止门闩；上一代已取消的 CTS 换新，供本代读取循环与工具取消使用。
            Interlocked.Exchange(ref _released, 0);
            Interlocked.Exchange(ref _stopped, 0);
            if (_cts.IsCancellationRequested)
            {
                _cts.Dispose();
                _cts = new CancellationTokenSource();
            }

            _session = session;
            foreach (var effect in start.Effects)
            {
                await ExecuteEffectAsync(effect).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }

        // 建连不持门闩：期间挂断 / 停止仍可进入状态机（Connecting 态按矩阵处理）。
        try
        {
            await session.StartAsync(options, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] 会话 {SessionId} 建连失败。", sessionId);
            await TransitionAndExecuteAsync(new CallFailed(sessionId, ex.Message)).ConfigureAwait(false);
            return false;
        }

        var connected = await TransitionAndExecuteAsync(new CallConnected(sessionId)).ConfigureAwait(false);
        if (!connected.Accepted)
        {
            // 建连期间会话已被挂断 / 失败收尾，不再启动读取循环。
            _logger.LogWarning("[AssistantSession] 会话 {SessionId} CallConnected 被拒绝，放弃启动读取循环。", sessionId);
            return false;
        }

        var token = _cts.Token;
        _readLoop = Task.Run(() => ReadLoopAsync(session, sessionId, token));
        _logger.LogInformation("[AssistantSession] 会话 {SessionId} 已启动。", sessionId);
        return true;
    }

    /// <summary>
    /// 处理一条 Domain 实时事件（由读取循环串行调用）：按类型映射为助理会话事件交状态机，
    /// SessionId 不匹配当前凭据由状态机 Ignored 兜底丢弃；音频事件不改状态只计数，跨会话/已作废回复的迟到字幕丢弃。
    /// </summary>
    public async Task HandleRealtimeEventAsync(RealtimeEvent evt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(evt);
        switch (evt)
        {
            case RealtimeClosedEvent closed:
                await TransitionAndExecuteAsync(new CallClosed(closed.SessionId)).ConfigureAwait(false);
                break;
            case RealtimeFailedEvent failed:
                await TransitionAndExecuteAsync(
                    new CallFailed(failed.SessionId, $"{failed.Code}: {failed.Message}")).ConfigureAwait(false);
                break;
            case RealtimeOutputInterruptedEvent interrupted:
                await TransitionAndExecuteAsync(
                    new OutputInterrupted(interrupted.SessionId, interrupted.ResponseId)).ConfigureAwait(false);
                break;
            case RealtimeResponseDoneEvent done:
                // 仅 Interrupting 态把 ResponseDone 视为打断收尾完成；其余状态不改状态。
                if (_machine.Current == AssistantCallState.Interrupting)
                {
                    await TransitionAndExecuteAsync(
                        new InterruptCompleted(done.SessionId, done.ResponseId)).ConfigureAwait(false);
                }
                else
                {
                    _logger.LogTrace("[AssistantSession] ResponseDone（{ResponseId}）非打断态，不改状态。", done.ResponseId);
                }

                break;
            case RealtimeToolCallEvent toolCall:
                // 工具事件不产生状态转移，调度在门闩外执行（见类型 remarks 的死锁说明）。
                await HandleToolCallAsync(toolCall, ct).ConfigureAwait(false);
                break;
            case RealtimeCaptionEvent caption:
                if (caption.SessionId != _machine.ActiveSessionId)
                {
                    // 与状态机 Ignored 口径一致：SessionId 不匹配当前凭据直接丢弃。
                    _logger.LogDebug("[AssistantSession] 字幕 SessionId 不匹配当前凭据，丢弃。");
                    break;
                }

                if (_invalidatedResponses.ContainsKey(caption.Caption.ResponseId))
                {
                    var dropped = Interlocked.Increment(ref _droppedCaptionCount);
                    _logger.LogDebug("[AssistantSession] 回复 {ResponseId} 已作废，丢弃迟到字幕（累计 {Count}）。",
                        caption.Caption.ResponseId, dropped);
                    break;
                }

                // 未作废：走既有媒体计数路径；字幕展示接缝仍留步骤 9。
                goto default;
            default:
                // 媒体事件：下行音频归 Provider（步骤 7/8），主程序无播放实体；字幕展示接缝留待步骤 6/9，本轮只计数可观测。
                var count = Interlocked.Increment(ref _mediaEventCount);
                _logger.LogTrace("[AssistantSession] 媒体事件 {EventType}（累计 {Count}），本轮不转发。",
                    evt.GetType().Name, count);
                break;
        }
    }

    /// <summary>
    /// 消费 hang_up 结束信号（可能来自工具回调线程，立即返回不阻塞工具结果回送）：
    /// HangUpRequested 接受 → 三件套副作用 → 后台执行 HangUpAsync 收尾；
    /// Ignored（重复挂断 / 迟到凭据）直接返回，不重复调用。
    /// </summary>
    public void HandleHangUpRequested(AssistantHangUpRequested signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        _ = HandleHangUpCoreAsync(signal);
    }

    /// <summary>
    /// 推入一段采集音频：仅 Active / Interrupting 且会话非 null 时转发 session.PushInput，否则丢弃。
    /// 非阻塞，可在音频采集回调线程直接调用。
    /// </summary>
    public void AcceptInput(ReadOnlySpan<float> samples, int sampleRate)
    {
        var session = Volatile.Read(ref _session);
        if (session is null)
        {
            return;
        }

        var state = _machine.Current;
        if (state is AssistantCallState.Active or AssistantCallState.Interrupting)
        {
            session.PushInput(samples, sampleRate);
        }
    }

    /// <summary>
    /// 强制收尾（幂等，Interlocked 门闩）：非 Idle 走 CallClosed 转移触发释放副作用；
    /// Idle（或转移被拒绝，如 Connecting 态）直接释放资源。
    /// </summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
        {
            return;
        }

        var sessionId = _machine.ActiveSessionId;
        if (_machine.Current != AssistantCallState.Idle && sessionId is not null)
        {
            var closed = await TransitionAndExecuteAsync(new CallClosed(sessionId)).ConfigureAwait(false);
            if (closed.Accepted)
            {
                return;
            }
        }

        // Idle 或 CallClosed 被拒绝（矩阵不接受该组合）：直接释放，保证资源不泄漏。
        await ReleaseCoreAsync().ConfigureAwait(false);
    }

    /// <summary>停止会话并释放取消源与门闩；重复调用安全。</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
        _gate.Dispose();
    }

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
    }

    /// <summary>
    /// 工具调用路径（门闩外）：交调度器执行（门控 / 去重 / 超时），结果映射回
    /// <see cref="AssistantToolResult"/> 绑定原 SessionId/CallId 后经回调回送；无回调则丢弃并记日志。
    /// </summary>
    private async Task HandleToolCallAsync(RealtimeToolCallEvent evt, CancellationToken ct)
    {
        var call = evt.Call;
        var result = await _dispatcher.DispatchAsync(call, ct).ConfigureAwait(false);
        var mapped = new AssistantToolResult(evt.SessionId, call.CallId, result.Success, result.ResultJson, result.Error);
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

    /// <summary>事件读取循环：串行消费 session.ReadAsync；取消正常退出；循环内异常 → CallFailed。</summary>
    private async Task ReadLoopAsync(IRealtimeConversationSession session, string sessionId, CancellationToken ct)
    {
        try
        {
            await foreach (var evt in session.ReadAsync(ct).WithCancellation(ct).ConfigureAwait(false))
            {
                await HandleRealtimeEventAsync(evt, ct).ConfigureAwait(false);
            }

            _logger.LogDebug("[AssistantSession] 会话 {SessionId} 事件流正常结束。", sessionId);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("[AssistantSession] 会话 {SessionId} 读取循环已取消，正常退出。", sessionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantSession] 会话 {SessionId} 读取循环异常。", sessionId);
            try
            {
                await TransitionAndExecuteAsync(new CallFailed(sessionId, ex.Message)).ConfigureAwait(false);
            }
            catch (Exception inner)
            {
                // 编排器已 Dispose（门闩释放）等场景：只记日志，不让任务未观察异常。
                _logger.LogError(inner, "[AssistantSession] 读取循环异常后的 CallFailed 转移未能执行。");
            }
        }
    }
}