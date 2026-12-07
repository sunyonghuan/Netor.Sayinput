using System.Text.Json.Nodes;

namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具参数 JSON Schema 构建器（Schema 子集 v1）。
/// 根对象固定为 type=object + properties + required；字段仅支持四种标量，
/// 不支持嵌套对象与数组。使用 <see cref="JsonNode"/> 手工构建，不依赖反射序列化，兼容 Native AOT。
/// 所有元数据合法性校验集中在 <see cref="Build"/>，非法元数据抛 <see cref="ArgumentException"/>。
/// </summary>
public static class AiToolSchemaBuilder
{
    /// <summary>
    /// 依据参数元数据列表构建 Schema JSON 文本（无缩进）。
    /// properties 键顺序与传入列表顺序一致；required 数组仅含必填字段名，无必填字段时省略 required 键。
    /// 空参数列表合法，输出 {"type":"object","properties":{}}。
    /// </summary>
    /// <param name="parameters">参数元数据列表，顺序即 Schema properties 键顺序。</param>
    /// <returns>根 type=object 的 JSON Schema 对象文本。</returns>
    /// <exception cref="ArgumentException">元数据不合法（字段名、默认值、约束等违反子集 v1 规则）。</exception>
    public static string Build(IReadOnlyList<AiToolParameterMetadata> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            Validate(parameter, seenNames);
        }

        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var parameter in parameters)
        {
            properties.Add(parameter.Name, BuildProperty(parameter));
            if (parameter.Required)
            {
                required.Add((JsonNode?)JsonValue.Create(parameter.Name));
            }
        }

        var root = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
        };
        if (required.Count > 0)
        {
            root["required"] = required;
        }

        return root.ToJsonString();
    }

    /// <summary>
    /// 校验单个参数元数据；不合法抛 <see cref="ArgumentException"/>，消息含字段名。
    /// </summary>
    private static void Validate(AiToolParameterMetadata parameter, HashSet<string> seenNames)
    {
        var name = parameter.Name;
        if (string.IsNullOrEmpty(name) || !IsCamelCase(name))
        {
            throw new ArgumentException(
                $"参数字段名「{name}」不合法：必须为 camelCase（首字母小写，仅含字母与数字）。", nameof(parameter));
        }

        if (!seenNames.Add(name))
        {
            throw new ArgumentException($"参数字段名「{name}」重复。", nameof(parameter));
        }

        if (parameter.Required && parameter.Default is not null)
        {
            throw new ArgumentException(
                $"参数「{name}」为必填（Required=true），Default 必须为 null。", nameof(parameter));
        }

        if (parameter.Default is not null && !IsDefaultTypeMatched(parameter.Kind, parameter.Default))
        {
            throw new ArgumentException(
                $"参数「{name}」的 Default 类型 {parameter.Default.GetType().Name} 与 Kind={parameter.Kind} 不符。",
                nameof(parameter));
        }

        if (parameter.EnumValues is not null)
        {
            if (parameter.Kind != AiToolParameterKind.String)
            {
                throw new ArgumentException(
                    $"参数「{name}」的 EnumValues 仅适用于 String 类型，当前 Kind={parameter.Kind}。", nameof(parameter));
            }

            if (parameter.EnumValues.Count == 0)
            {
                throw new ArgumentException($"参数「{name}」的 EnumValues 非 null 时不得为空列表。", nameof(parameter));
            }

            foreach (var value in parameter.EnumValues)
            {
                if (string.IsNullOrEmpty(value))
                {
                    throw new ArgumentException($"参数「{name}」的 EnumValues 不得含空串。", nameof(parameter));
                }
            }
        }

        if (parameter.Minimum is not null || parameter.Maximum is not null)
        {
            if (parameter.Kind is AiToolParameterKind.String or AiToolParameterKind.Boolean)
            {
                throw new ArgumentException(
                    $"参数「{name}」的 Minimum/Maximum 仅适用于 Integer/Number，当前 Kind={parameter.Kind}。",
                    nameof(parameter));
            }

            if (parameter.Minimum is not null && parameter.Maximum is not null
                && parameter.Minimum.Value > parameter.Maximum.Value)
            {
                throw new ArgumentException(
                    $"参数「{name}」的 Minimum（{parameter.Minimum.Value}）不得大于 Maximum（{parameter.Maximum.Value}）。",
                    nameof(parameter));
            }
        }

        if (parameter.MinLength is not null || parameter.MaxLength is not null)
        {
            if (parameter.Kind != AiToolParameterKind.String)
            {
                throw new ArgumentException(
                    $"参数「{name}」的 MinLength/MaxLength 仅适用于 String 类型，当前 Kind={parameter.Kind}。",
                    nameof(parameter));
            }

            if (parameter.MinLength is < 0 || parameter.MaxLength is < 0)
            {
                throw new ArgumentException($"参数「{name}」的 MinLength/MaxLength 不得为负。", nameof(parameter));
            }

            if (parameter.MinLength is not null && parameter.MaxLength is not null
                && parameter.MinLength.Value > parameter.MaxLength.Value)
            {
                throw new ArgumentException(
                    $"参数「{name}」的 MinLength（{parameter.MinLength.Value}）不得大于 MaxLength（{parameter.MaxLength.Value}）。",
                    nameof(parameter));
            }
        }
    }

    /// <summary>
    /// camelCase 判定：首字母小写（a-z），其余仅字母与数字（a-z、A-Z、0-9）。
    /// </summary>
    private static bool IsCamelCase(string name)
    {
        if (name[0] is < 'a' or > 'z')
        {
            return false;
        }

        foreach (var c in name)
        {
            var isLetterOrDigit = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9';
            if (!isLetterOrDigit)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Default 运行时类型与 Kind 匹配判定：
    /// String→string；Integer→int/long；Number→double/float/decimal/int/long；Boolean→bool。
    /// </summary>
    private static bool IsDefaultTypeMatched(AiToolParameterKind kind, object value) => kind switch
    {
        AiToolParameterKind.String => value is string,
        AiToolParameterKind.Integer => value is int or long,
        AiToolParameterKind.Number => value is double or float or decimal or int or long,
        AiToolParameterKind.Boolean => value is bool,
        _ => false,
    };

    /// <summary>
    /// 构建单个字段的 Schema 对象；type 与 description 必写，其余键仅在元数据非 null 时写入。
    /// </summary>
    private static JsonObject BuildProperty(AiToolParameterMetadata parameter)
    {
        var property = new JsonObject
        {
            ["type"] = MapTypeName(parameter.Kind),
            ["description"] = parameter.Description,
        };

        if (parameter.Default is not null)
        {
            property["default"] = CreateDefaultValue(parameter.Kind, parameter.Default);
        }

        if (parameter.EnumValues is not null)
        {
            var enumArray = new JsonArray();
            foreach (var value in parameter.EnumValues)
            {
                enumArray.Add((JsonNode?)JsonValue.Create(value));
            }

            property["enum"] = enumArray;
        }

        if (parameter.Minimum is not null)
        {
            property["minimum"] = JsonValue.Create(parameter.Minimum.Value);
        }

        if (parameter.Maximum is not null)
        {
            property["maximum"] = JsonValue.Create(parameter.Maximum.Value);
        }

        if (parameter.MinLength is not null)
        {
            property["minLength"] = JsonValue.Create(parameter.MinLength.Value);
        }

        if (parameter.MaxLength is not null)
        {
            property["maxLength"] = JsonValue.Create(parameter.MaxLength.Value);
        }

        return property;
    }

    /// <summary>
    /// Kind 到 JSON Schema type 名的映射。
    /// </summary>
    private static string MapTypeName(AiToolParameterKind kind) => kind switch
    {
        AiToolParameterKind.String => "string",
        AiToolParameterKind.Integer => "integer",
        AiToolParameterKind.Number => "number",
        AiToolParameterKind.Boolean => "boolean",
        _ => throw new ArgumentException($"不支持的参数类型：{kind}。Schema 子集 v1 仅支持四种标量。", nameof(kind)),
    };

    /// <summary>
    /// 按 Kind 将 Default 归一化为对应 JSON 标量：
    /// String→string；Integer→long；Number→double；Boolean→bool。
    /// 调用前已通过 <see cref="IsDefaultTypeMatched"/> 校验，此处不再兜底。
    /// </summary>
    private static JsonNode CreateDefaultValue(AiToolParameterKind kind, object value) => kind switch
    {
        AiToolParameterKind.String => JsonValue.Create((string)value),
        AiToolParameterKind.Integer => JsonValue.Create(Convert.ToInt64(value)),
        AiToolParameterKind.Number => JsonValue.Create(Convert.ToDouble(value)),
        AiToolParameterKind.Boolean => JsonValue.Create((bool)value),
        _ => throw new ArgumentException($"不支持的参数类型：{kind}。", nameof(kind)),
    };
}