namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 助理工具执行结果：主程序对一次工具调用的回执，须绑定原会话与调用标识。
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制；会话关闭后不得回送。</param>
/// <param name="ResponseId">发起调用的回复标识；结果必须绑定原 session/response/call。</param>
/// <param name="CallId">原调用的不透明标识，按相等匹配对应 ToolCall。</param>
/// <param name="Success">是否执行成功；false 时 Error 必填。</param>
/// <param name="ResultJson">成功时的结果 JSON 文本；失败时为 null。</param>
/// <param name="Error">失败时的错误描述；成功时为 null。</param>
public sealed record AssistantToolResult(
    string SessionId,
    string ResponseId,
    string CallId,
    bool Success,
    string? ResultJson,
    string? Error);