namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具调用上下文：三项标识由主程序调度时构造，模型不可填写，不出现在参数 Schema 中。
/// </summary>
/// <param name="SessionId">实时会话标识。</param>
/// <param name="ResponseId">本次模型响应标识。</param>
/// <param name="CallId">本次工具调用标识，用于把结果回填到对应调用。</param>
public sealed record AiToolCallContext(
    string SessionId,
    string ResponseId,
    string CallId);