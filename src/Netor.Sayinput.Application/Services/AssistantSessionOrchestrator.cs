using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.Realtime;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Services;

/// <summary>
/// 助理会话编排器骨架（4c 裁定 1）：组合 <see cref="AssistantCallStateMachine"/>、
/// <see cref="AiToolDispatcher"/> 与 <see cref="HangUpTool"/>，把 Domain 实时事件映射为
/// 助理会话事件并逐条执行转移副作用；不直接改听写主循环（PipelineHostedService / TransitionTable）。
/// 下行播放归 Provider（步骤 7/8），主程序无播放实体；字幕经 <see cref="OnCaption"/> 送 UI，工具结果回送原会话或 <see cref="OnToolResult"/>。
/// </summary>
/// <remarks>
/// 线程模型：事件读取循环串行处理下行事件；
/// <see cref="HandleHangUpRequested"/> 可能来自工具回调线程。状态机要求单写者，
/// 所有 machine.Transition + 副作用执行段用 <see cref="SemaphoreSlim"/>(1,1) 串行化（await 内持有）。
/// 工具调度在门闩之外执行：工具事件不产生状态转移，调度器自身线程安全且带会话门控；
/// 若在门闩内等待工具完成，hang_up 结束信号回调将与本编排器抢锁形成死锁。
/// 不使用反射，兼容 Native AOT。
/// </remarks>
public sealed partial class AssistantSessionOrchestrator : IAsyncDisposable
{
    private const string OverloadedCode = "Overloaded";
    private readonly AssistantCallStateMachine _machine;
    private readonly AiToolDispatcher _dispatcher;
    private readonly HangUpTool _hangUpTool;
    private Func<AssistantToolResult, Task>? _onToolResult;
    private readonly TimeSpan _hangUpTimeout;
    private readonly ILogger<AssistantSessionOrchestrator> _logger;
    private readonly Func<IRealtimeConversationSession, CancellationToken>? _getBusinessRevoked;
    private readonly Action<IRealtimeConversationSession>? _stopInput;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private SessionBinding? _session;
    private CancellationTokenSource _cts = new();
    private Task? _readLoop;
    private int _released;
    private long _mediaEventCount;
    private long _droppedCaptionCount;
    // 作废回复集合：读取在事件读取循环（门闩外），写入/清空均在门闩内副作用执行段，
    // 用 ConcurrentDictionary 保证并发读安全；顺序队列仅门闩内访问，无需额外锁。
    private readonly ConcurrentDictionary<string, byte> _invalidatedResponses = new(StringComparer.Ordinal);
    private readonly Queue<string> _invalidatedOrder = new();

    /// <summary>
    /// onToolResult 可覆盖会话的 ISupportsToolResult 回送；getBusinessRevoked 按宿主实例取一次工具撤权令牌，
    /// 未提供时不附加撤权条件。该令牌不控制事件读取、字幕或会话生命周期。
    /// stopInput 仅同步封住原宿主的输入，不撤销工具权限、不等待写出。
    /// hangUpTimeout 为回送、挂断与等待 CallClosed 的共享预算，协议上限 6 秒；
    /// logger 为 null 时用 NullLogger。激活会话时联动 <see cref="HangUpTool.Reset"/>。
    /// </summary>
    public AssistantSessionOrchestrator(
        AssistantCallStateMachine machine,
        AiToolDispatcher dispatcher,
        HangUpTool hangUpTool,
        Func<AssistantToolResult, Task>? onToolResult = null,
        TimeSpan? hangUpTimeout = null,
        ILogger<AssistantSessionOrchestrator>? logger = null,
        Func<IRealtimeConversationSession, CancellationToken>? getBusinessRevoked = null,
        Action<IRealtimeConversationSession>? stopInput = null)
    {
        _machine = machine;
        _dispatcher = dispatcher;
        _hangUpTool = hangUpTool;
        _onToolResult = onToolResult;
        _getBusinessRevoked = getBusinessRevoked;
        _stopInput = stopInput;
        var limit = TimeSpan.FromSeconds(6);
        _hangUpTimeout = hangUpTimeout is { } timeout && timeout < limit ? timeout : limit;
        _logger = logger ?? NullLogger<AssistantSessionOrchestrator>.Instance;
    }

    /// <summary>当前连接状态（只读转发状态机快照，跨线程可见性由调用方自行保证）。</summary>
    public AssistantCallState State => _machine.Current;

    /// <summary>最近一次 <see cref="StartAssistantAsync"/> 返回 false 的原因（建连异常消息或状态机拒绝）；供唤醒处理器把可行动的原因带给用户。</summary>
    public string? LastStartFailureReason { get; private set; }

    /// <summary>累计丢弃的迟到字幕条数（回复已作废或跨会话），供测试观测。</summary>
    public long DroppedCaptionCount => Interlocked.Read(ref _droppedCaptionCount);

    /// <summary>会话结束通知：每次资源释放完成后调用一次，停输入时不会提前通知。</summary>
    public Func<Task>? OnStopped { get; set; }

    /// <summary>
    /// 字幕出口：每条通过校验（SessionId 匹配当前凭据、回复未作废）的 <see cref="RealtimeCaptionEvent"/>
    /// 调用一次，参数为事件内的 <see cref="AssistantCaption"/>（非终稿为聚合快照，终稿为完整文本）。
    /// 为 null 时只计数不转发；回调抛异常只记日志，不影响会话与状态机。
    /// </summary>
    public Func<AssistantCaption, Task>? OnCaption { get; set; }

    /// <summary>工具结果回送回调。未设置时向原会话的 <see cref="ISupportsToolResult"/> 回送。</summary>
    public Func<AssistantToolResult, Task>? OnToolResult
    {
        get => _onToolResult;
        set => _onToolResult = value;
    }

    /// <summary>
    /// 启动助理会话：仅 Idle / Failed 可启动（否则返回 false）；CallStartRequested 接受后执行激活副作用，
    /// await 会话建连，成功后 CallConnected 并启动事件读取循环。
    /// 建连抛异常 → CallFailed 并返回 false（资源留待收尾事件、停止或下次重试释放）。
    /// </summary>
    public Task<bool> StartAssistantAsync(
        string sessionId, RealtimeSessionOptions options, IRealtimeConversationSession session, CancellationToken ct)
        => StartAndBindAsync(sessionId, options, session, ct, onBound: null);

    // 接受绑定后，建连期间也可能已被挂断并释放；调用方只负责释放从未被接管的实例。
    internal async Task<bool> StartAndBindAsync(
        string sessionId, RealtimeSessionOptions options, IRealtimeConversationSession session, CancellationToken ct,
        Action? onBound)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(session);

        SessionBinding binding;
        LastStartFailureReason = null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Failed 仍持有原绑定。先完成解绑和释放，再为新一代重置释放门闩和 CTS。
            if (_machine.Current == AssistantCallState.Failed && _session is { } failed)
            {
                await StopBoundSessionAsync(failed).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }

            if (_session is not null || _machine.Current is not (AssistantCallState.Idle or AssistantCallState.Failed))
            {
                LastStartFailureReason = string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    AssistantSpeechText.StartRejectedByState, _machine.Current);
                _logger.LogDebug("[AssistantSession] 启动被拒绝：当前状态 {State} 不允许启动。", _machine.Current);
                return false;
            }

            var businessRevoked = _getBusinessRevoked?.Invoke(session) ?? CancellationToken.None;
            var start = _machine.Transition(new CallStartRequested(sessionId));
            if (!start.Accepted)
            {
                LastStartFailureReason = AssistantSpeechText.StartRejectedByStateMachine;
                return false;
            }

            // 新会话代次：归零释放门闩；上一代已取消的 CTS 换新，供本代读取循环与工具取消使用。
            Interlocked.Exchange(ref _released, 0);
            if (_cts.IsCancellationRequested)
            {
                _cts.Dispose();
                _cts = new CancellationTokenSource();
            }

            binding = new SessionBinding(sessionId, session, _cts.Token, businessRevoked,
                new IdleClock(Volatile.Read(ref _idleSettings)));
            Volatile.Write(ref _session, binding);
            onBound?.Invoke();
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
            LastStartFailureReason = ex.Message;
            await TransitionAndExecuteAsync(new CallFailed(sessionId, ex.Message), binding).ConfigureAwait(false);
            return false;
        }

        var connected = await TransitionAndExecuteAsync(new CallConnected(sessionId), binding).ConfigureAwait(false);
        if (!connected.Accepted)
        {
            // 建连期间会话已被挂断 / 失败收尾，不再启动读取循环。
            LastStartFailureReason = AssistantSpeechText.ConnectAborted;
            _logger.LogWarning("[AssistantSession] 会话 {SessionId} CallConnected 被拒绝，放弃启动读取循环。", sessionId);
            return false;
        }

        _ = IdleLoopAsync(binding);
        _readLoop = Task.Run(() => ReadLoopAsync(binding));
        _logger.LogInformation("[AssistantSession] 会话 {SessionId} 已启动。", sessionId);
        return true;
    }

    /// <summary>
    /// 处理一条 Domain 实时事件（由读取循环串行调用）：按类型映射为助理会话事件交状态机，
    /// SessionId 不匹配当前凭据由状态机 Ignored 兜底丢弃；音频事件不改状态只计数，跨会话/已作废回复的迟到字幕丢弃，通过校验的字幕经 <see cref="OnCaption"/> 转发。
    /// </summary>
    public Task HandleRealtimeEventAsync(RealtimeEvent evt, CancellationToken ct)
        => HandleEventCoreAsync(evt, Volatile.Read(ref _session), ct);

    private async Task HandleEventCoreAsync(RealtimeEvent evt, SessionBinding? source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(evt);
        switch (evt)
        {
            case RealtimeClosedEvent closed:
                _logger.LogInformation(
                    "[AssistantSession] 收到会话关闭：SessionId={SessionId}, Reason={Reason}。",
                    closed.SessionId, closed.Reason);
                await TransitionAndExecuteAsync(new CallClosed(closed.SessionId), source).ConfigureAwait(false);
                break;
            case RealtimeFailedEvent { Fatal: true, Code: OverloadedCode } overload:
                await CloseOverloadedAsync(source, overload.SessionId).ConfigureAwait(false);
                break;
            case RealtimeFailedEvent failed:
                _logger.LogWarning(
                    "[AssistantSession] 收到会话失败：SessionId={SessionId}, Code={Code}, Message={Message}。",
                    failed.SessionId, failed.Code, failed.Message);
                await TransitionAndExecuteAsync(
                    new CallFailed(failed.SessionId, $"{failed.Code}: {failed.Message}"), source).ConfigureAwait(false);
                break;
            case RealtimeOutputInterruptedEvent interrupted:
                await TransitionAndExecuteAsync(
                    new OutputInterrupted(interrupted.SessionId, interrupted.ResponseId), source).ConfigureAwait(false);
                break;
            case RealtimeResponseDoneEvent done when source is not null && done.SessionId == source.Id:
                // 模型回复结束：用户可能随后开口，空闲计时从头算。
                source.Idle.Reset();
                // 仅 Interrupting 态把 ResponseDone 视为打断收尾完成；其余状态不改状态。
                if (_machine.Current == AssistantCallState.Interrupting)
                {
                    await TransitionAndExecuteAsync(
                        new InterruptCompleted(done.SessionId, done.ResponseId), source).ConfigureAwait(false);
                }
                else
                {
                    _logger.LogTrace("[AssistantSession] ResponseDone（{ResponseId}）非打断态，不改状态。", done.ResponseId);
                }

                break;
            case RealtimeToolCallEvent toolCall:
                // 工具事件不产生状态转移，调度在门闩外执行（见类型 remarks 的死锁说明）。
                await HandleToolCallAsync(toolCall, source, ct).ConfigureAwait(false);
                break;
            case RealtimeCaptionEvent caption:
                if (source is null || caption.SessionId != source.Id || !ReferenceEquals(source, Volatile.Read(ref _session)))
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

                // 模型正在回复：字幕到达即重置空闲计时，随后经 OnCaption 送 UI 展示。
                source.Idle.Reset();
                var mediaCount = Interlocked.Increment(ref _mediaEventCount);
                _logger.LogTrace("[AssistantSession] 字幕 {ResponseId}/{TurnId}（终稿={IsFinal}，累计 {Count}）。",
                    caption.Caption.ResponseId, caption.Caption.TurnId, caption.Caption.IsFinal, mediaCount);
                await DispatchCaptionAsync(caption.Caption).ConfigureAwait(false);
                break;
            default:
                // 下行音频等其他媒体事件：归 Provider（步骤 7/8），主程序无播放实体，本轮只计数可观测。
                var count = Interlocked.Increment(ref _mediaEventCount);
                _logger.LogTrace("[AssistantSession] 媒体事件 {EventType}（累计 {Count}），本轮不转发。",
                    evt.GetType().Name, count);
                break;
        }
    }

    /// <summary>
    /// 消费 hang_up 结束信号（可能来自工具回调线程，立即返回不阻塞工具结果回送）：
    /// 接受后立即撤销新工具权限，后台等原调用回送结束才挂断；独立信号无需等待回送。
    /// Ignored（重复挂断 / 迟到凭据）直接返回，不重复调用。
    /// </summary>
    public void HandleHangUpRequested(AssistantHangUpRequested signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        _ = HandleHangUpCoreAsync(Volatile.Read(ref _session), signal);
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
            session.Instance.PushInput(samples, sampleRate);
        }
    }

    /// <summary>强制收尾仅作用于调用时的绑定，不能在等门闩期间切到新会话。</summary>
    public Task StopAsync() => StopIfCurrentAsync(expected: null);

    /// <summary>停止会话并释放取消源与门闩；重复调用安全。</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
        _gate.Dispose();
    }

    /// <summary>事件读取循环：串行消费 session.ReadAsync；取消正常退出；循环内异常 → CallFailed。</summary>
    private async Task ReadLoopAsync(SessionBinding source)
    {
        var sessionId = source.Id;
        var ct = source.Lifetime;
        try
        {
            RealtimeEvent? terminal = null;
            await foreach (var evt in source.Instance.ReadAsync(ct).WithCancellation(ct).ConfigureAwait(false))
            {
                if (!ReferenceEquals(source, Volatile.Read(ref _session)))
                {
                    return;
                }

                // 挂断收尾和过载都可能释放宿主。先退出原会话的枚举，避免释放等待自己的读端。
                if (string.Equals(evt.SessionId, sessionId, StringComparison.Ordinal) &&
                    (evt is RealtimeClosedEvent or RealtimeFailedEvent { Fatal: true, Code: OverloadedCode } ||
                     (evt is RealtimeFailedEvent && _machine.Current == AssistantCallState.HangingUp)))
                {
                    terminal = evt;
                    break;
                }

                await HandleEventCoreAsync(evt, source, ct).ConfigureAwait(false);
            }

            if (terminal is not null)
            {
                await HandleEventCoreAsync(terminal, source, ct).ConfigureAwait(false);
                return;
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
                await TransitionAndExecuteAsync(new CallFailed(sessionId, ex.Message), source).ConfigureAwait(false);
            }
            catch (Exception inner)
            {
                // 编排器已 Dispose（门闩释放）等场景：只记日志，不让任务未观察异常。
                _logger.LogError(inner, "[AssistantSession] 读取循环异常后的 CallFailed 转移未能执行。");
            }
        }
    }

    // 读取循环与工具持有原始绑定，不能用重开后的宿主、令牌或回送口处理迟到事件。
    private sealed record SessionBinding(
        string Id, IRealtimeConversationSession Instance, CancellationToken Lifetime,
        CancellationToken BusinessRevoked, IdleClock Idle)
    {
        // 在 _gate 内与泵一起登记。挂断只启动解绑，释放时复用同一任务。
        public Func<Task>? ResetCapture { get; set; }
        public Task? CaptureResetTask { get; set; }

        // 仅在派发 hang_up 到回送结束期间登记，旧代次与同名但不同标识的调用不能解除等待。
        public ConcurrentDictionary<AssistantHangUpRequested, HangUpCall> HangUpCalls { get; } = new();
    }

    private sealed class HangUpCall(AssistantHangUpRequested key)
    {
        public AssistantHangUpRequested Key { get; } = key;
        public Task<AssistantTransitionResult>? Approval { get; set; }
        public TaskCompletionSource ReplyFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}