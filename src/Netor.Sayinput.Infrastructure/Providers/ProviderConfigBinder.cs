using System.Globalization;
using System.Text.Json;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// 把 <c>fields[]</c> 的声明值与配置文件里的 JSON 值双向归一（05 §5.2、S4）。
/// 转换失败不抛，返回 <c>false</c> + 原因，由设置页把该字段标红。
/// </summary>
public static class ProviderConfigBinder
{
    /// <summary>按 manifest <c>type</c> 把 JSON 值转成运行期对象。</summary>
    public static bool TryBind(ProviderField field, JsonElement value, out object? bound, out string? error)
    {
        bound = null;
        error = null;

        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            bound = DefaultFor(field);
            return true;
        }

        switch (field.Type)
        {
            case ProviderFieldType.String:
            case ProviderFieldType.Text:
            case ProviderFieldType.Path:
            case ProviderFieldType.Enum:
                if (value.ValueKind != JsonValueKind.String)
                {
                    error = "需要字符串";
                    return false;
                }

                bound = value.GetString() ?? string.Empty;
                return true;

            case ProviderFieldType.Int:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number))
                {
                    error = "需要整数";
                    return false;
                }

                bound = number;
                return true;

            case ProviderFieldType.Bool:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    error = "需要布尔值";
                    return false;
                }

                bound = value.GetBoolean();
                return true;

            case ProviderFieldType.List:
                if (value.ValueKind != JsonValueKind.Array)
                {
                    error = "需要字符串数组";
                    return false;
                }

                var items = new List<string>();
                foreach (var element in value.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.String)
                    {
                        error = "数组元素必须是字符串";
                        return false;
                    }

                    items.Add(element.GetString() ?? string.Empty);
                }

                bound = items.ToArray();
                return true;

            default:
                error = "未知字段类型";
                return false;
        }
    }

    /// <summary>把运行期对象写成 JSON 值。类型不符时返回 false，不抛。</summary>
    public static bool TryWrite(ProviderField field, object? value, out JsonElement element, out string? error)
    {
        element = default;
        error = null;

        if (value is null)
        {
            element = JsonSerializer.SerializeToElement<object?>(null);
            return true;
        }

        switch (field.Type)
        {
            case ProviderFieldType.String:
            case ProviderFieldType.Text:
            case ProviderFieldType.Path:
            case ProviderFieldType.Enum:
                if (value is not string text)
                {
                    error = "需要字符串";
                    return false;
                }

                element = JsonSerializer.SerializeToElement(text);
                return true;

            case ProviderFieldType.Int:
                if (value is not long and not int)
                {
                    error = "需要整数";
                    return false;
                }

                element = JsonSerializer.SerializeToElement(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                return true;

            case ProviderFieldType.Bool:
                if (value is not bool flag)
                {
                    error = "需要布尔值";
                    return false;
                }

                element = JsonSerializer.SerializeToElement(flag);
                return true;

            case ProviderFieldType.List:
                if (value is not IEnumerable<string> strings)
                {
                    error = "需要字符串数组";
                    return false;
                }

                element = JsonSerializer.SerializeToElement(strings.ToArray());
                return true;

            default:
                error = "未知字段类型";
                return false;
        }
    }

    /// <summary>
    /// 字段缺省值（05 §5.1）：显式 <c>default</c> 优先；否则 string/text/path 为 <c>""</c>，
    /// int 为 <c>0</c>，bool 为 <c>false</c>，enum 取首个选项，list 为 <c>[]</c>。
    /// </summary>
    public static object? DefaultFor(ProviderField field)
    {
        if (field.Default is { } declared && TryBind(field, declared, out var bound, out _))
        {
            return bound;
        }

        if (field.Type == ProviderFieldType.Enum)
        {
            return field.Constraints?.Options is { Count: > 0 } options
                ? options[0].Value
                : string.Empty;
        }

        return ValueForType(field.Type);
    }

    private static object? ValueForType(ProviderFieldType type) => type switch
    {
        ProviderFieldType.String or ProviderFieldType.Text or ProviderFieldType.Path => string.Empty,
        ProviderFieldType.Int => 0L,
        ProviderFieldType.Bool => false,
        ProviderFieldType.Enum => string.Empty,
        ProviderFieldType.List => Array.Empty<string>(),
        _ => null,
    };
}
