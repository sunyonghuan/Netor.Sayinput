using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.StateMachine;

/// <summary>
/// 助理会话纯状态机转移结果：Accepted 表示事件被接受，Effects 为待编排层执行的副作用描述。
/// Ignored 表示事件被拒绝或迟到（SessionId 与当前凭据不等），无任何副作用。
/// </summary>
public sealed record AssistantTransitionResult(
    bool Accepted,
    AssistantCallState Previous,
    AssistantCallState Next,
    IReadOnlyList<AssistantCallEffect> Effects)
{
    /// <summary>拒绝/迟到事件的共享结果：不接受、无状态变化、无副作用。</summary>
    public static readonly AssistantTransitionResult Ignored =
        new(false, default, default, Array.Empty<AssistantCallEffect>());
}