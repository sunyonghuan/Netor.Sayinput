using System.Text.RegularExpressions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Providers;

/// <summary>
/// 规则 9 / 10：字段与约束声明（05 §5）。从 <see cref="ManifestValidator"/> 拆出，
/// 避免单文件过长（架构测试上限 400 行）。
/// </summary>
internal static partial class ManifestFieldRules
{
    [GeneratedRegex(ProviderManifest.FieldKeyPattern, RegexOptions.CultureInvariant)]
    private static partial Regex FieldKeyRegex();

    /// <summary>逐字段校验 key 格式与唯一性、type 枚举、约束与类型匹配、长度上限。</summary>
    public static void CheckFields(
        IReadOnlyList<ProviderField> fields,
        IReadOnlyList<ProviderCommand> commands,
        List<ManifestViolation> violations)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var field in fields)
        {
            if (!FieldKeyRegex().IsMatch(field.Key))
            {
                violations.Add(Violate(
                    ManifestValidator.Rules.Fields,
                    ManifestValidator.Messages.FieldInvalid,
                    $"key=\"{field.Key}\" 不符合命名规则"));
                continue;
            }

            if (!seen.Add(field.Key))
            {
                violations.Add(Violate(
                    ManifestValidator.Rules.Fields,
                    ManifestValidator.Messages.FieldInvalid,
                    $"key={field.Key} 重复"));
                continue;
            }

            if (field.Type == ProviderFieldType.Unknown)
            {
                violations.Add(Violate(
                    ManifestValidator.Rules.Fields,
                    ManifestValidator.Messages.FieldInvalid,
                    $"key={field.Key} 的 type 不在枚举内"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(field.Label) || field.Label.Length > ProviderManifest.MaxFieldLabelLength)
            {
                violations.Add(Violate(
                    ManifestValidator.Rules.Fields,
                    ManifestValidator.Messages.FieldInvalid,
                    $"key={field.Key} 的 label 缺失或超过 {ProviderManifest.MaxFieldLabelLength} 字符"));
            }

            if (field.Help is { Length: > ProviderManifest.MaxFieldHelpLength })
            {
                violations.Add(Violate(
                    ManifestValidator.Rules.Fields,
                    ManifestValidator.Messages.FieldInvalid,
                    $"key={field.Key} 的 help 超过 {ProviderManifest.MaxFieldHelpLength} 字符"));
            }

            CheckConstraints(field, violations);
            CheckDefaultType(field, violations);
            CheckChoices(field, commands, violations);
        }
    }

    /// <summary>规则 10：约束与类型匹配，如 enum 必须有 options 且 value 唯一。</summary>
    private static void CheckConstraints(ProviderField field, List<ManifestViolation> violations)
    {
        var c = field.Constraints;

        // enum 的候选值有两个来源：固定的 constraints.options，或运行期由命令拉取的 choices（§5.5）。
        // 声明了 choices 就算满足「必须有候选值」，否则会与 §5.5 相互矛盾。
        var needsOptions = ProviderFieldTypes.RequiresOptions(field.Type) && field.Choices is null;

        if (c is null)
        {
            if (needsOptions)
            {
                violations.Add(Violate(
                    ManifestValidator.Rules.FieldConstraints,
                    ManifestValidator.Messages.FieldConstraintsInvalid,
                    $"key={field.Key} 为 enum 但缺少 constraints.options"));
            }

            return;
        }

        if (c.Pattern is not null && !ProviderFieldTypes.SupportsPattern(field.Type))
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 的类型 {ProviderFieldTypes.ToName(field.Type)} 不支持 pattern"));
        }

        if ((c.Min is not null || c.Max is not null) && !ProviderFieldTypes.SupportsNumericRange(field.Type))
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 的类型 {ProviderFieldTypes.ToName(field.Type)} 不支持 min/max"));
        }

        if ((c.MinLength is not null || c.MaxLength is not null) && !ProviderFieldTypes.SupportsLength(field.Type))
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 的类型 {ProviderFieldTypes.ToName(field.Type)} 不支持 minLength/maxLength"));
        }

        if (c.ItemPattern is not null && !ProviderFieldTypes.SupportsItemPattern(field.Type))
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 的类型 {ProviderFieldTypes.ToName(field.Type)} 不支持 itemPattern"));
        }

        if (c.Options is not null && field.Type != ProviderFieldType.Enum)
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 的类型 {ProviderFieldTypes.ToName(field.Type)} 不支持 options"));
        }

        if (needsOptions)
        {
            if (c.Options is not { Count: > 0 })
            {
                violations.Add(Violate(
                    ManifestValidator.Rules.FieldConstraints,
                    ManifestValidator.Messages.FieldConstraintsInvalid,
                    $"key={field.Key} 为 enum 但 constraints.options 为空"));
                return;
            }

            var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var option in c.Options)
            {
                if (string.IsNullOrWhiteSpace(option.Value))
                {
                    violations.Add(Violate(
                        ManifestValidator.Rules.FieldConstraints,
                        ManifestValidator.Messages.FieldConstraintsInvalid,
                        $"key={field.Key} 的 options 存在空 value"));
                    return;
                }

                if (!values.Add(option.Value))
                {
                    violations.Add(Violate(
                        ManifestValidator.Rules.FieldConstraints,
                        ManifestValidator.Messages.FieldConstraintsInvalid,
                        $"key={field.Key} 的 options value=\"{option.Value}\" 重复"));
                    return;
                }
            }
        }

        if (c.Min is not null && c.Max is not null && c.Min > c.Max)
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 的 min 大于 max"));
        }

        if (c.MinLength is not null && c.MaxLength is not null && c.MinLength > c.MaxLength)
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 的 minLength 大于 maxLength"));
        }
    }

    /// <summary>
    /// <c>fields[].choices</c>（05 §5.5）：只能用在可下拉的类型上，且必须指向本 manifest 声明的命令。
    /// 引用不到命令时下拉永远拉不到东西，属于声明错误，在注册时就拦住。
    /// </summary>
    private static void CheckChoices(
        ProviderField field,
        IReadOnlyList<ProviderCommand> commands,
        List<ManifestViolation> violations)
    {
        if (field.Choices is not { } choices)
        {
            return;
        }

        if (field.Type is not (ProviderFieldType.String or ProviderFieldType.Enum))
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 的类型 {ProviderFieldTypes.ToName(field.Type)} 不支持 choices"));
            return;
        }

        if (field.Type == ProviderFieldType.Enum && field.Constraints?.Options is { Count: > 0 })
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 同时声明了 choices 与 options"));
            return;
        }

        if (string.IsNullOrWhiteSpace(choices.Command))
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 的 choices.command 为空"));
            return;
        }

        if (!commands.Any(c => string.Equals(c.Name, choices.Command, StringComparison.Ordinal)))
        {
            violations.Add(Violate(
                ManifestValidator.Rules.Commands,
                ManifestValidator.Messages.CommandInvalid,
                $"key={field.Key} 的 choices.command=\"{choices.Command}\" 未在 commands 中声明"));
        }
    }

    private static void CheckDefaultType(ProviderField field, List<ManifestViolation> violations)
    {
        if (field.Default is not { } value)
        {
            return;
        }

        var ok = field.Type switch
        {
            ProviderFieldType.String or ProviderFieldType.Text or ProviderFieldType.Enum or ProviderFieldType.Path =>
                value.ValueKind == System.Text.Json.JsonValueKind.String,
            ProviderFieldType.Int => value.ValueKind == System.Text.Json.JsonValueKind.Number
                && value.TryGetInt64(out _),
            ProviderFieldType.Bool => value.ValueKind is System.Text.Json.JsonValueKind.True
                or System.Text.Json.JsonValueKind.False,
            ProviderFieldType.List => value.ValueKind == System.Text.Json.JsonValueKind.Array
                && value.EnumerateArray().All(e => e.ValueKind == System.Text.Json.JsonValueKind.String),
            _ => true,
        };

        if (!ok)
        {
            violations.Add(Violate(
                ManifestValidator.Rules.FieldConstraints,
                ManifestValidator.Messages.FieldConstraintsInvalid,
                $"key={field.Key} 的 default 与 type={ProviderFieldTypes.ToName(field.Type)} 不匹配"));
        }
    }

    private static ManifestViolation Violate(int rule, string message, string? subject) =>
        new() { Rule = rule, Message = message, Subject = subject };
}
