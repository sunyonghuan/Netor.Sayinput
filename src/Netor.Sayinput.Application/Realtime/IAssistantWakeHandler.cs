namespace Netor.Sayinput.Application.Realtime;

/// <summary>
/// 语音唤醒进入助理实时会话的入口（主程序接线设计 §1）。
/// <para>由 <c>PipelineHostedService</c> 在进入听写状态机之前调用；返回 <see cref="AssistantStartResult"/>，成功表示本次唤醒已被助理接管，失败时带可区分的原因。</para>
/// </summary>
public interface IAssistantWakeHandler
{
    /// <summary>助理模式是否开启（<c>assistant.enabled</c>）；关闭时唤醒一律走听写。</summary>
    bool IsEnabled { get; }

    /// <summary>当前是否有活跃的助理会话。</summary>
    bool IsActive { get; }

    /// <summary>
    /// 尝试以本次唤醒启动助理会话。已活跃时直接返回成功（幂等，不重复启动）；
    /// 未开启或启动失败时返回带具体原因的结果，由调用方记录日志并播报，不回落听写。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    Task<AssistantStartResult> TryStartAsync(CancellationToken ct);

    /// <summary>
    /// PTT 抢占：助理会话活跃时用户按下 PTT，先结束助理会话再放行听写。
    /// <paramref name="allowFallback"/> 对应 <c>assistant.allowDictationFallback</c>：为 false 时不结束会话，返回 false 表示忽略本次 PTT。
    /// </summary>
    Task<bool> PreemptForPttAsync(bool allowFallback, CancellationToken ct);

    /// <summary>
    /// 结束当前助理会话（托盘「立即休眠」等用户主动收尾）。幂等：没有活跃会话时直接返回。
    /// </summary>
    Task HangUpAsync();
}
