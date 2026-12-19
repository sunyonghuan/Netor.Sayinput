using System.Text.Json;
using System.Text.Json.Serialization;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 供应商配置里「候选 id → 显示名」对照表的读写工具。
/// 下拉候选由 <c>fields[].choices</c> 命令在运行期拉取，磁盘上只有 id 没有名称；
/// 这里把对照表存进 provider config.json 的保留键，重启后用它把 id 还原成显示名。
/// </summary>
internal static partial class ProviderChoiceLabels
{
    /// <summary>
    /// 写入 provider config.json 的内部保留键，用于重启后还原显示名；
    /// 以下划线开头避免与 manifest 字段冲突。
    /// </summary>
    public const string Key = "_choiceLabels";

    /// <summary>
    /// 复制 <paramref name="existing"/>，把 <paramref name="fieldKey"/> 对应的 {id:名称} 合并进保留键。
    /// 保留键结构为 {fieldKey:{id:名称}}；已存在时只替换本 fieldKey 的表，不覆盖其它 fieldKey 的表。
    /// </summary>
    public static Dictionary<string, object?> Merge(
        IReadOnlyDictionary<string, object?> existing,
        string fieldKey,
        IReadOnlyList<ProviderEnumOption> choices)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(fieldKey);
        ArgumentNullException.ThrowIfNull(choices);

        // 未知键从磁盘读回时是 JsonElement（对象），先读出其它 fieldKey 的表，再合并本字段的表。
        var tables = ReadTables(existing.GetValueOrDefault(Key));
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var choice in choices)
        {
            labels[choice.Value] = choice.Label;
        }

        tables[fieldKey] = JsonSerializer.SerializeToElement(
            labels, ProviderChoiceLabelsJsonContext.Default.DictionaryStringString);

        var merged = new Dictionary<string, object?>(existing, StringComparer.Ordinal);
        merged[Key] = JsonSerializer.SerializeToElement(
            tables, ProviderChoiceLabelsJsonContext.Default.DictionaryStringJsonElement);
        return merged;
    }

    /// <summary>
    /// 从保留键对照表里查 <paramref name="fieldKey"/> 下 <paramref name="id"/> 对应的名称；查不到返回 null。
    /// </summary>
    public static string? TryResolve(object? raw, string fieldKey, string id)
    {
        ArgumentNullException.ThrowIfNull(fieldKey);

        if (string.IsNullOrEmpty(id)
            || raw is not JsonElement element || element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(fieldKey, out var table) || table.ValueKind != JsonValueKind.Object
            || !table.TryGetProperty(id, out var label) || label.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return label.GetString();
    }

    /// <summary>读出保留键下的 {fieldKey:表}；缺失或结构不符时给空表。</summary>
    private static Dictionary<string, JsonElement> ReadTables(object? raw)
    {
        var tables = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (raw is JsonElement element && element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                tables[property.Name] = property.Value.Clone();
            }
        }

        return tables;
    }

    /// <summary>本类专用的源生成上下文：只登记扁平 map，不做反射序列化（AGENTS.md §6.1）。</summary>
    [JsonSerializable(typeof(Dictionary<string, JsonElement>))]
    [JsonSerializable(typeof(Dictionary<string, string>))]
    private sealed partial class ProviderChoiceLabelsJsonContext : JsonSerializerContext
    {
    }
}