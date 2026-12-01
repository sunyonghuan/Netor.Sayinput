namespace Netor.Sayinput.Domain.Providers;

/// <summary>manifest 的 <c>fields[].type</c> 枚举（05 §5.2）。新增类型只能扩展本枚举。</summary>
public enum ProviderFieldType
{
    /// <summary>未知类型，校验失败。</summary>
    Unknown = 0,

    /// <summary>单行文本。</summary>
    String = 1,

    /// <summary>多行文本。</summary>
    Text = 2,

    /// <summary>整数。</summary>
    Int = 3,

    /// <summary>布尔开关。</summary>
    Bool = 4,

    /// <summary>枚举下拉，必须在 <c>constraints.options</c> 给出选项。</summary>
    Enum = 5,

    /// <summary>文件或目录路径，首版只做文本编辑加浏览。</summary>
    Path = 6,

    /// <summary>字符串数组，界面按逗号分隔单行编辑。</summary>
    List = 7,
}

/// <summary><c>type</c> 字面量与枚举互转，只认契约写明的取值。</summary>
public static class ProviderFieldTypes
{
    public static ProviderFieldType Parse(string? value) => value switch
    {
        "string" => ProviderFieldType.String,
        "text" => ProviderFieldType.Text,
        "int" => ProviderFieldType.Int,
        "bool" => ProviderFieldType.Bool,
        "enum" => ProviderFieldType.Enum,
        "path" => ProviderFieldType.Path,
        "list" => ProviderFieldType.List,
        _ => ProviderFieldType.Unknown,
    };

    public static string ToName(ProviderFieldType type) => type switch
    {
        ProviderFieldType.String => "string",
        ProviderFieldType.Text => "text",
        ProviderFieldType.Int => "int",
        ProviderFieldType.Bool => "bool",
        ProviderFieldType.Enum => "enum",
        ProviderFieldType.Path => "path",
        ProviderFieldType.List => "list",
        _ => string.Empty,
    };

    /// <summary>该类型是否接受 <c>constraints.min</c> / <c>max</c>（05 §5.3）。</summary>
    public static bool SupportsNumericRange(ProviderFieldType type) => type == ProviderFieldType.Int;

    /// <summary>该类型是否接受 <c>constraints.pattern</c>（05 §5.3）。</summary>
    public static bool SupportsPattern(ProviderFieldType type) =>
        type is ProviderFieldType.String or ProviderFieldType.Text or ProviderFieldType.Path;

    /// <summary>该类型是否接受 <c>constraints.minLength</c> / <c>maxLength</c>（05 §5.3）。</summary>
    public static bool SupportsLength(ProviderFieldType type) =>
        type is ProviderFieldType.String or ProviderFieldType.Text or ProviderFieldType.Path or ProviderFieldType.List;

    /// <summary>该类型是否必须提供 <c>constraints.options</c>（05 §5.3）。</summary>
    public static bool RequiresOptions(ProviderFieldType type) => type == ProviderFieldType.Enum;

    /// <summary>该类型是否接受 <c>constraints.itemPattern</c>（05 §5.3）。</summary>
    public static bool SupportsItemPattern(ProviderFieldType type) => type == ProviderFieldType.List;
}
