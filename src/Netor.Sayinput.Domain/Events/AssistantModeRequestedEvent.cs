using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

/// <summary>
/// 请求进入语音助理模式。故意不登记进 <c>TransitionTable</c>：
/// 由 <c>PipelineHostedService</c> 在助理可用时接管（与唤醒词进入助理是同一路径）；
/// 助理不可用时该事件落到状态机被 Ignored，不会误写缓冲。
/// </summary>
public sealed record AssistantModeRequestedEvent : PipelineEvent;
