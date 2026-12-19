using System.Text.Json;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 按 manifest <c>fields[]</c> 生成设置页分组（05 §5.4 渲染顺序）。
/// 纯排序，无 IO、无 providerId 判断；两家供应商的字段声明不同，自然得到不同表单。
/// </summary>
public static class ProviderFormBuilder
{
    /// <summary><c>advanced = true</c> 的字段统一收进这个分组标题。</summary>
    public const string AdvancedGroupTitle = "高级";

    /// <summary>
    /// 生成分组：先普通组、后「高级」组；组按首次出现顺序；组内 <c>order</c> 升序，
    /// <c>order</c> 相同按声明顺序；<c>required</c> 且无默认值的字段在相同 <c>order</c> 时置顶。
    /// <paramref name="choiceLabels"/> 是 config.json 保留键里的候选名称对照表，可省略：省略时从
    /// <paramref name="values"/> 的保留键读取，用于把动态下拉的 id 还原成显示名。
    /// </summary>
    public static IReadOnlyList<ProviderFieldGroup> Build(
        IReadOnlyList<ProviderField> fields,
        IReadOnlyDictionary<string, object?> values,
        object? choiceLabels = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(values);

        // 保留键属于未知键，从磁盘读回时就是 JsonElement（对象）。
        var labels = choiceLabels ?? values.GetValueOrDefault(ProviderChoiceLabels.Key);

        var normal = new List<(ProviderField Field, int DeclaredIndex, ProviderFieldRow Row)>();
        var advanced = new List<(ProviderField Field, int DeclaredIndex, ProviderFieldRow Row)>();

        for (var index = 0; index < fields.Count; index++)
        {
            var field = fields[index];
            var value = values.TryGetValue(field.Key, out var stored) ? stored : ReadDefault(field);
            var row = new ProviderFieldRow(field, value, labels);

            if (field.Advanced)
            {
                advanced.Add((field, index, row));
            }
            else
            {
                normal.Add((field, index, row));
            }
        }

        var groups = new List<ProviderFieldGroup>();

        foreach (var group in GroupInOrder(normal))
        {
            groups.Add(new ProviderFieldGroup(group.Title, group.Rows, isAdvanced: false));
        }

        if (advanced.Count > 0)
        {
            var rows = Order(advanced).Select(item => item.Row).ToArray();
            groups.Add(new ProviderFieldGroup(AdvancedGroupTitle, rows, isAdvanced: true));
        }

        return groups;
    }

    /// <summary>普通字段按 <c>group</c> 首次出现顺序分组，组内按 <see cref="Order"/> 排序。</summary>
    private static IEnumerable<(string Title, IReadOnlyList<ProviderFieldRow> Rows)> GroupInOrder(
        List<(ProviderField Field, int DeclaredIndex, ProviderFieldRow Row)> items)
    {
        var titles = new List<string>();

        foreach (var item in items)
        {
            var title = RowGroupTitle(item.Field);
            if (!titles.Contains(title, StringComparer.Ordinal))
            {
                titles.Add(title);
            }
        }

        foreach (var title in titles)
        {
            var rows = items
                .Where(item => string.Equals(RowGroupTitle(item.Field), title, StringComparison.Ordinal))
                .ToList();

            yield return (title, Order(rows).Select(item => item.Row).ToArray());
        }
    }

    /// <summary>
    /// 已存配置缺少该键时取出 manifest <c>default</c>（05 §5.1 表末、06 §3.1「缺键按 default 处理」）。
    /// 未声明 <c>default</c> 时返回 null，由 <see cref="ProviderFieldRow"/> 按类型回落
    /// （string/text/path 为 ""、int 为 0、bool 为 false、enum 取首个选项、list 为 []）。
    /// </summary>
    private static object? ReadDefault(ProviderField field)
    {
        if (field.Default is not { } element)
        {
            return null;
        }

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetInt64(out var number) ? number : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Array => element.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString() ?? string.Empty)
                .ToArray(),
            _ => null,
        };
    }


    /// <summary>
    /// 组内排序：<c>order</c> 升序（缺省视为声明顺序的隐式序号），相同 <c>order</c> 时
    /// 「必填且无默认值」置顶，再按声明顺序。
    /// </summary>
    private static List<(ProviderField Field, int DeclaredIndex, ProviderFieldRow Row)> Order(
        List<(ProviderField Field, int DeclaredIndex, ProviderFieldRow Row)> items) =>
        items
            .OrderBy(item => item.Field.Order ?? item.DeclaredIndex)
            .ThenBy(item => item.Field.Required && item.Field.Default is null ? 0 : 1)
            .ThenBy(item => item.DeclaredIndex)
            .ToList();

    private static string RowGroupTitle(ProviderField field) =>
        string.IsNullOrWhiteSpace(field.Group) ? ProviderFieldRow.DefaultGroup : field.Group!;
}
