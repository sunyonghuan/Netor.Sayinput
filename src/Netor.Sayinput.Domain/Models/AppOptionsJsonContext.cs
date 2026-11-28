using System.Text.Json.Serialization;

namespace Netor.Sayinput.Domain.Models;

/// <summary>
/// AppOptions 配置模型的 JSON 源生成上下文，满足 Native AOT 约束（04 §4.4）。
/// 键名采用 camelCase（07 §2.1），缩进 2 空格（07 §3.1）。
/// 枚举经各枚举上的 <see cref="JsonStringEnumConverter{TEnum}"/> 序列化为字符串。
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppOptions))]
[JsonSerializable(typeof(UpdateOptions))]
public partial class AppOptionsJsonContext : JsonSerializerContext
{
}
