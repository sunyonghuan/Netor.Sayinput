using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 支持回送工具执行结果的实时会话（realtime 双工协议 0x13 ToolResult）。
/// </summary>
/// <remarks>
/// 由主程序侧的会话宿主实现；Application 在工具执行完成后经本接口把结果送回 Provider。
/// 不支持本接口的会话实现直接丢弃工具结果并记日志。
/// </remarks>
public interface ISupportsToolResult
{
    /// <summary>把工具执行结果回送给 Provider。</summary>
    /// <param name="result">工具执行结果，须绑定原 sessionId/responseId/callId。</param>
    /// <param name="ct">取消令牌。</param>
    Task SendToolResultAsync(AssistantToolResult result, CancellationToken ct);
}
