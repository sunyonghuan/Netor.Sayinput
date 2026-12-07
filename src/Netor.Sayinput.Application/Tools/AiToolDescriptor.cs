namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具描述：注册表向模型声明的一项工具，与 Domain 的 RealtimeToolDescriptor 一一映射。
/// </summary>
/// <param name="Name">工具名，会话内唯一，模型按此名调用。</param>
/// <param name="Description">工具用途说明，供模型判断何时调用。</param>
/// <param name="ParametersJson">完整参数 JSON Schema 对象文本，根 type=object。</param>
public sealed record AiToolDescriptor(
    string Name,
    string Description,
    string ParametersJson);