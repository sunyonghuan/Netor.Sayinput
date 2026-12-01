using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// 原始 JSON 模型到领域模型的字段/命令映射。从 <see cref="ManifestReader"/> 拆出，
/// 避免单文件过长（架构测试上限 400 行）。只做形态转换，不做规则判定。
/// </summary>
internal static class ManifestMapper
{
    public static IReadOnlyList<ProviderField> ToFields(List<ManifestFieldJson>? items)
    {
        if (items is null || items.Count == 0)
        {
            return [];
        }

        return items
            .Select(item => new ProviderField
            {
                Key = item.Key ?? string.Empty,
                Label = item.Label ?? string.Empty,
                Type = ProviderFieldTypes.Parse(item.Type),
                Group = item.Group,
                Order = item.Order,
                Required = item.Required ?? false,
                Default = item.Default,
                Placeholder = item.Placeholder,
                Help = item.Help,
                Advanced = item.Advanced ?? false,
                Constraints = ToConstraints(item.Constraints),
                Choices = ToChoices(item.Choices),
            })
            .ToArray();
    }

    public static IReadOnlyList<ProviderCommand> ToCommands(List<ManifestCommandJson>? items)
    {
        if (items is null || items.Count == 0)
        {
            return [];
        }

        return items
            .Select(item => new ProviderCommand
            {
                Name = item.Name ?? string.Empty,
                Label = item.Label ?? string.Empty,
                Description = item.Description,
                Icon = item.Icon,
                TimeoutMs = item.TimeoutMs ?? 0,
                Progress = item.Progress ?? ProviderCommandProgress.None,
                ShowOutput = item.ShowOutput ?? true,
                Args = ToArgs(item.Args),
            })
            .ToArray();
    }

    private static IReadOnlyList<ProviderCommandArg> ToArgs(List<ManifestArgJson>? items)
    {
        if (items is null || items.Count == 0)
        {
            return [];
        }

        return items
            .Select(item => new ProviderCommandArg
            {
                Key = item.Key ?? string.Empty,
                Label = item.Label ?? string.Empty,
                Type = ProviderFieldTypes.Parse(item.Type),
                Required = item.Required ?? false,
                Default = item.Default,
                Constraints = ToConstraints(item.Constraints),
            })
            .ToArray();
    }

    private static ProviderFieldChoices? ToChoices(ManifestChoicesJson? json) =>
        json is null
            ? null
            : new ProviderFieldChoices
            {
                Command = json.Command ?? string.Empty,
                Label = json.Label,
            };

    private static ProviderFieldConstraints? ToConstraints(ManifestConstraintsJson? json)
    {
        if (json is null)
        {
            return null;
        }

        return new ProviderFieldConstraints
        {
            Pattern = json.Pattern,
            MinLength = json.MinLength,
            MaxLength = json.MaxLength,
            Min = json.Min,
            Max = json.Max,
            Options = json.Options is { Count: > 0 } options
                ? options
                    .Select(o => new ProviderEnumOption
                    {
                        Value = o.Value ?? string.Empty,
                        Label = o.Label ?? string.Empty,
                    })
                    .ToArray()
                : null,
            ItemPattern = json.ItemPattern,
        };
    }
}
