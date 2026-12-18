using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.Audio;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Realtime;

/// <summary>
/// 语音唤醒进入助理实时会话的入口（主程序接线设计 §1，9c 批次 B11b）。
/// <para>
/// 职责：判定助理是否可用、组装 <see cref="RealtimeSessionOptions"/>、委托
/// <see cref="AssistantSessionOrchestrator"/> 建连，成功后把采集音频经
/// <see cref="AssistantUplinkPump"/> 接到实时会话；PTT 抢占时按
/// <c>assistant.allowDictationFallback</c> 决定结束会话或忽略本次 PTT。
/// </para>
/// </summary>
/// <remarks>
/// 依赖方向：仅 Application → Domain，不引用 Infrastructure；不使用反射与动态代码，兼容 Native AOT。
/// <list type="bullet">
/// <item><c>assistant.enabled</c> 为 true 但 realtime 槽位未选供应商时 <see cref="IsEnabled"/> 返回 false，
/// 唤醒自然回落听写；<c>allowDictationFallback=false</c> 时的「助理不可用提示」属界面范围，本批只记日志。</item>
/// <item>model / voiceId 传空串，表示由 <c>speechs/</c> 适配子进程按自身 <c>config.json</c> 自读（契约 09 §3）。</item>
/// <item>会话结束时由编排器 OnStopped 复位采集；工具结果由编排器按原宿主及工具令牌回送。</item>
/// </list>
/// </remarks>
public sealed class AssistantWakeHandler : IAssistantWakeHandler, IAsyncDisposable
{
    private readonly AssistantSessionOrchestrator _orchestrator;
    private readonly AssistantUplinkPump _pump;
    private readonly IRealtimeConversationSessionFactory _factory;
    private readonly IProviderRegistry _registry;
    private readonly AppOptions _options;
    private readonly IAudioCapture _audioCapture;
    private readonly AiToolRegistry _toolRegistry;
    private readonly IUserSpeechActivity _speechActivity;
    private readonly ILogger<AssistantWakeHandler> _logger;

    private int _disposed;
    private int _captureAttached;

    /// <summary>
    /// 构造唤醒入口。全部依赖经构造函数注入；logger 为 null 时用 NullLogger。
    /// </summary>
    public AssistantWakeHandler(
        AssistantSessionOrchestrator orchestrator,
        AssistantUplinkPump pump,
        IRealtimeConversationSessionFactory factory,
        IProviderRegistry registry,
        AppOptions options,
        IAudioCapture audioCapture,
        AiToolRegistry toolRegistry,
        IUserSpeechActivity? speechActivity = null,
        ILogger<AssistantWakeHandler>? logger = null)
    {
        _orchestrator = orchestrator;
        _pump = pump;
        _factory = factory;
        _registry = registry;
        _options = options;
        _audioCapture = audioCapture;
        _toolRegistry = toolRegistry;
        _speechActivity = speechActivity ?? new NullSpeechActivity();
        _logger = logger ?? NullLogger<AssistantWakeHandler>.Instance;
    }

    /// <summary>
    /// 助理模式是否可用：<c>assistant.enabled</c> 开启且 realtime 槽位已选供应商。
    /// 开启但未选供应商时返回 false，由 <c>PipelineHostedService</c> 自然回落听写。
    /// </summary>
    public bool IsEnabled
        => _options.Assistant.Enabled && !string.IsNullOrEmpty(_registry.Active(ProviderSlot.Realtime)?.Id);

    /// <summary>当前是否有活跃的助理会话（建连中 / 通话中 / 打断中）。</summary>
    public bool IsActive
        => _orchestrator.State is AssistantCallState.Active
            or AssistantCallState.Connecting
            or AssistantCallState.Interrupting;

    /// <summary>
    /// 尝试以本次唤醒启动助理会话。已活跃时直接返回 true（幂等，不重复启动）；
    /// 未开启、未选供应商或启动失败时返回带具体原因的结果，由调用方记录日志并播报，不回落听写。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    public async Task<AssistantStartResult> TryStartAsync(CancellationToken ct)
    {
        // 1. 已活跃：幂等返回成功。
        if (IsActive)
        {
            return AssistantStartResult.Started;
        }

        // 2. 未开启：带原因返回，不建连。
        if (!_options.Assistant.Enabled)
        {
            return new AssistantStartResult(AssistantStartOutcome.Disabled, AssistantSpeechText.Disabled);
        }

        // 3. 取当前实时供应商描述符；未选供应商时带原因返回。
        var descriptor = _registry.Active(ProviderSlot.Realtime);
        if (descriptor is null)
        {
            if (!_options.Assistant.AllowDictationFallback)
            {
                _logger.LogWarning("[AssistantWake] 助理模式已开启但未选择实时供应商，且不允许回落听写。");
            }

            return new AssistantStartResult(AssistantStartOutcome.NoRealtimeProvider, AssistantSpeechText.NoRealtimeProvider);
        }

        // 4. 生成 32 位小写十六进制会话标识。
        var sessionId = Guid.NewGuid().ToString("N");

        // 空闲自动挂断（闭环修正 B）：按本地 VAD 判定用户活动，assistant.idleHangUpSeconds 秒无活动即挂断。
        _orchestrator.ConfigureIdleHangUp(TimeSpan.FromSeconds(Math.Clamp(_options.Assistant.IdleHangUpSeconds, 5, 600)), _speechActivity);

        // 5. 创建实时会话宿主。
        var session = _factory.Create(sessionId, descriptor.Id);

        // 6. 组装会话参数：model / voiceId 留空由子进程自读。
        var tools = _toolRegistry.Descriptors
            .Select(d => new RealtimeToolDescriptor(d.Name, d.Description, d.ParametersJson))
            .ToList()
            .AsReadOnly();
        var sessionOptions = new RealtimeSessionOptions(
            descriptor.Id,
            Model: string.Empty,
            VoiceId: string.Empty,
            tools,
            TimeSpan.FromMilliseconds(_options.Assistant.HangUpTimeoutMs));

        // 7. 建连；失败释放会话并回落。
        _orchestrator.OnStopped = ResetCaptureAsync;
        bool started;
        try
        {
            started = await _orchestrator.StartAssistantAsync(sessionId, sessionOptions, session, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantWake] 助理会话 {SessionId} 启动时抛出异常。", sessionId);
            await DisposeSessionQuietlyAsync(session).ConfigureAwait(false);
            return ConnectFailed(ex.Message);
        }

        if (!started)
        {
            await DisposeSessionQuietlyAsync(session).ConfigureAwait(false);
            return ConnectFailed(_orchestrator.LastStartFailureReason);
        }

        // 8. 绑定上行泵并打开连续采集开关。
        try
        {
            // 读循环可能在建连返回前就收到过载末帧；不能在 OnStopped 之后重新打开旧会话采集。
            bool attached = await _orchestrator.TryAttachInputAsync(session, async () =>
            {
                await _pump.Attach(session, ct).ConfigureAwait(false);
                _audioCapture.ContinuousUplinkEnabled = true;
                Interlocked.Exchange(ref _captureAttached, 1);
            }).ConfigureAwait(false);
            if (!attached)
            {
                return ConnectFailed(AssistantSpeechText.ConnectAborted);
            }

            _logger.LogInformation("[AssistantWake] 助理会话 {SessionId} 已接管本次唤醒。", sessionId);
            return AssistantStartResult.Started;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AssistantWake] 助理会话 {SessionId} 绑定上行泵失败。", sessionId);
            await StopCoreAsync().ConfigureAwait(false);
            return new AssistantStartResult(
                AssistantStartOutcome.UplinkFailed,
                AssistantSpeechText.WithDetail(AssistantSpeechText.UplinkFailed, ex.Message));
        }
    }

    /// <summary>
    /// PTT 抢占：助理会话活跃时用户按下 PTT，先结束助理会话再放行听写。
    /// </summary>
    /// <param name="allowFallback">对应 <c>assistant.allowDictationFallback</c>；为 false 时不结束会话。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>true 表示放行听写；false 表示忽略本次 PTT。</returns>
    public async Task<bool> PreemptForPttAsync(bool allowFallback, CancellationToken ct)
    {
        if (!IsActive)
        {
            return true;
        }

        if (!allowFallback)
        {
            _logger.LogDebug("[AssistantWake] 助理会话活跃且不允许回落，忽略本次 PTT。");
            return false;
        }

        await StopCoreAsync().ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// 结束当前助理会话（托盘「立即休眠」）；没有活跃会话时不做任何事。
    /// </summary>
    public async Task HangUpAsync()
    {
        if (!IsActive)
        {
            return;
        }

        await StopCoreAsync().ConfigureAwait(false);
    }

    /// <summary>释放：结束会话并释放上行泵（幂等）。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopCoreAsync().ConfigureAwait(false);
        await _pump.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 结束助理会话：先关连续采集开关，再解绑上行泵，最后由编排器收尾。
    /// </summary>
    private async Task StopCoreAsync()
    {
        await ResetCaptureAsync().ConfigureAwait(false);
        await _orchestrator.StopAsync().ConfigureAwait(false);
    }

    /// <summary>会话结束：关闭连续采集开关并解绑上行泵（幂等）。</summary>
    private async Task ResetCaptureAsync()
    {
        if (Interlocked.Exchange(ref _captureAttached, 0) == 0)
        {
            return;
        }

        _audioCapture.ContinuousUplinkEnabled = false;
        await _pump.Detach().ConfigureAwait(false);
    }

    /// <summary>无信号源时的空实现：永不触发活动事件，空闲计时只由模型回复事件重置。</summary>
    private sealed class NullSpeechActivity : IUserSpeechActivity
    {
        public event Action? SpeechDetected
        {
            add { }
            remove { }
        }
    }

    /// <summary>建连失败结果：原因后拼接编排器记录的失败详情或异常消息。</summary>
    private static AssistantStartResult ConnectFailed(string? detail)
        => new(AssistantStartOutcome.ConnectFailed,
            AssistantSpeechText.WithDetail(AssistantSpeechText.ConnectFailed, detail));

    /// <summary>释放未启动成功的会话；异常只记日志，不影响回落。</summary>
    private async Task DisposeSessionQuietlyAsync(IRealtimeConversationSession session)
    {
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AssistantWake] 释放未启动的实时会话时抛出异常，已忽略。");
        }
    }
}
