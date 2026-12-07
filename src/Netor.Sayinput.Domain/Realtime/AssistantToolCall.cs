namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 助理工具调用请求：模型要求主程序执行的一次工具调用。
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制；会话失效后不得执行。</param>
/// <param name="ResponseId">发起调用的回复标识；结果必须绑定原 session/response/call。</param>
/// <param name="CallId">调用标识，不透明字符串；仅在同一 session 内按相等去重，重复调用回送缓存结果。</param>
/// <param name="Name">工具名称，须与 SessionOpen 声明的工具描述匹配。</param>
/// <param name="ArgumentsJson">完整的工具参数 JSON 对象文本；增量已由 Provider 聚合，主程序负责验证。</param>
public sealed record AssistantToolCall(
    string SessionId,
    string ResponseId,
    string CallId,
    string Name,
    string ArgumentsJson);