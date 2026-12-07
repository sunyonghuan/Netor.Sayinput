namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 实时会话工具描述：对应实时协议 tools 对象数组中的一项 {name, description, parameters}。
/// </summary>
/// <param name="Name">工具名称，模型侧按此名发起调用，须与会话内唯一。</param>
/// <param name="Description">工具用途说明，供模型判断何时调用。</param>
/// <param name="ParametersJson">参数的 JSON Schema 对象文本，对应协议中的 parameters 字段。</param>
public sealed record RealtimeToolDescriptor(
    string Name,
    string Description,
    string ParametersJson);