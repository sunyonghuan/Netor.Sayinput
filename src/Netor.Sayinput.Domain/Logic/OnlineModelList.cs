using System.Text.Json;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 解析 OpenAI 兼容 <c>GET /models</c> 的响应体（04 线上整理方案 §6.5）。
/// <para>
/// 只认 <c>data[].id</c>：这是 OpenAI、DeepSeek、SiliconFlow、vLLM、LM Studio 等实现的共同字段。
/// 手写走查而不走反射序列化，保持与仓库其他 JSON 处理一致的 AOT 约束。
/// </para>
/// </summary>
public static class OnlineModelList
{
    /// <summary>
    /// 取出所有模型名，去空白、去重、按序排列。
    /// 空串或结构不符时返回空集合——「拿不到名字」不等于「请求失败」，调用方自行决定提示。
    /// </summary>
    public static IReadOnlyList<string> Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IsEmpty)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(utf8.ToArray());
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("id", out var id)
                    || id.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var name = id.GetString()?.Trim() ?? string.Empty;
                if (name.Length > 0 && seen.Add(name))
                {
                    names.Add(name);
                }
            }

            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
