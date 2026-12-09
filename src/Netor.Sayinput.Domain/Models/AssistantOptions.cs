namespace Netor.Sayinput.Domain.Models;

/// <summary>
/// 助理模式（会话编排）的主程序侧行为开关，对应 config.json 的 <c>assistant</c> 节（09-配置与槽位契约 §2）。
/// 只放行为开关，不放端点、密钥、模型、音色等供应商参数——那些由 <c>speechs/&lt;id&gt;/config.json</c> 承载。
/// 三个属性均带默认值，旧配置缺整个 <c>assistant</c> 节时取默认，听写相关行为零变化。
/// </summary>
public sealed record AssistantOptions
{
    /// <summary>JSON 键 <c>assistant.enabled</c>。助理模式总开关；<see langword="false"/> 时语音唤醒仍走既有听写链路，不建实时会话。</summary>
    public bool Enabled { get; init; } = false;

    /// <summary>
    /// JSON 键 <c>assistant.hangUpTimeoutMs</c>。挂断收尾等待 <c>CallClosed</c> 的上限（毫秒），
    /// 与 <c>AssistantSessionOrchestrator</c> 的 <c>hangUpTimeout</c> 默认值对齐。
    /// </summary>
    public int HangUpTimeoutMs { get; init; } = 6000;

    /// <summary>
    /// JSON 键 <c>assistant.allowDictationFallback</c>。<see cref="Enabled"/> 为 <see langword="true"/>
    /// 但 <c>provider.active.realtime</c> 为空或不可用时，是否回落到既有听写链路；
    /// <see langword="false"/> 时唤醒后直接提示「助理模式不可用」。
    /// </summary>
    public bool AllowDictationFallback { get; init; } = true;
}
