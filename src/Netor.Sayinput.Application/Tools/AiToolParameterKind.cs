namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具参数的标量类型（Schema 子集 v1）。
/// v1 仅支持 string / integer / number / boolean 四种标量；
/// 嵌套对象与数组不在子集内，注册时由 <see cref="AiToolSchemaBuilder"/> 拒绝。
/// </summary>
public enum AiToolParameterKind
{
    /// <summary>字符串，对应 JSON Schema type=string。</summary>
    String,

    /// <summary>整数，对应 JSON Schema type=integer。</summary>
    Integer,

    /// <summary>浮点数，对应 JSON Schema type=number。</summary>
    Number,

    /// <summary>布尔值，对应 JSON Schema type=boolean。</summary>
    Boolean,
}