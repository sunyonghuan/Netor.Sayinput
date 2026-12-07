using System.Text.Json.Nodes;

namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>
/// 把「用户写的 JSON」叠加到「默认 JSON」之上的深合并（07 §2.3）。
/// <para>
/// 为什么必须合并而不能直接反序列化：<see cref="Netor.Sayinput.Domain.Models.AppOptions"/>
/// 的属性初始化器（<c>= new()</c>）在反序列化缺键时**不会生效**，拿到的是 <c>null</c> 或 <c>0</c>。
/// 这不是理论风险：线上卷的种子 edition.json 只写 asr / polish / provider 三段，
/// 反序列化后 <c>paths</c> 为 null，组合根解析日志目录时空引用，程序在写第一条日志之前就退出。
/// 配置加载路径一直靠这份合并兜底，种子读取也必须走同一条路。
/// </para>
/// </summary>
public static class JsonOptionMerge
{
    /// <summary>把 <paramref name="user" /> 合并进 <paramref name="defaults" />：同键递归，用户在则用用户值。</summary>
    public static JsonObject Merge(JsonObject user, JsonObject defaults)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(defaults);

        var merged = (JsonObject)user.DeepClone();

        foreach (var (key, defaultValue) in defaults)
        {
            if (merged.TryGetPropertyValue(key, out var existing) && existing is JsonObject userChild && defaultValue is JsonObject defaultChild)
            {
                merged[key] = Merge(userChild, defaultChild);
            }
            else if (!merged.ContainsKey(key))
            {
                // 显式写 null 不覆盖：那多半是用户或脚本的意图，且 null 会被反序列化成 default(T)，
                // 与「缺键」等价，交给上层判空更安全。
                merged[key] = defaultValue?.DeepClone();
            }
        }

        return merged;
    }
}
