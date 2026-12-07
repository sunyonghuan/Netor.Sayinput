namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 工具调用事件（realtime 双工协议 §4 ToolCall；助理模式方案 §3.2 约束 5）：模型请求主程序执行工具。
/// <para>
/// Provider 子进程不得执行任何工具实现；本事件必须回到 Application 校验并执行，
/// 工具按 SessionId/ResponseId/CallId 关联，结果绑定原标识回送。
/// 过期会话、重复 CallId 的调用必须拒绝或回送缓存结果，不再次执行。
/// </para>
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制。</param>
/// <param name="Call">工具调用请求，含 ResponseId/CallId、工具名与完整参数 JSON 文本。</param>
public sealed record RealtimeToolCallEvent(string SessionId, AssistantToolCall Call)
    : RealtimeEvent(SessionId);