namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具单个参数的元数据（Schema 子集 v1）。
/// Schema 生成与参数绑定共用本元数据与默认值，保证两侧语义一致。
/// 本 record 不做构造校验，全部合法性校验在 <see cref="AiToolSchemaBuilder.Build"/> 中执行。
/// </summary>
/// <param name="Name">camelCase JSON 字段名：首字母小写，仅含字母与数字。</param>
/// <param name="Kind">参数标量类型，v1 仅四种标量，见 <see cref="AiToolParameterKind"/>。</param>
/// <param name="Description">参数用途说明，必写入 Schema 的 description。</param>
/// <param name="Required">是否必填；为 true 时 <paramref name="Default"/> 必须为 null。</param>
/// <param name="Default">
/// 默认值。非 null 表示参数可选：调用省略该字段或显式传 null 时应用此默认值。
/// 类型须与 <paramref name="Kind"/> 匹配：String→string；Integer→int/long；
/// Number→double/float/decimal/int/long；Boolean→bool。
/// </param>
/// <param name="EnumValues">允许取值枚举，仅 String 适用；非 null 时不得为空列表且不得含空串。</param>
/// <param name="Minimum">数值下限（含），仅 Integer/Number 适用；不得大于 <paramref name="Maximum"/>。</param>
/// <param name="Maximum">数值上限（含），仅 Integer/Number 适用。</param>
/// <param name="MinLength">字符串最小长度，仅 String 适用；不得为负，不得大于 <paramref name="MaxLength"/>。</param>
/// <param name="MaxLength">字符串最大长度，仅 String 适用；不得为负。</param>
public sealed record AiToolParameterMetadata(
    string Name,
    AiToolParameterKind Kind,
    string Description,
    bool Required,
    object? Default = null,
    IReadOnlyList<string>? EnumValues = null,
    double? Minimum = null,
    double? Maximum = null,
    int? MinLength = null,
    int? MaxLength = null);