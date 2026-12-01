using System.Text.Json.Serialization;

namespace Netor.Sayinput.Providers.Echo;

/// <summary>
/// CLI 命令的 stdout 结果对象（05 §6.3）：<c>{"ok":bool,"message":string,"data":{...}}</c>。
/// 用强类型而非 <c>Dictionary&lt;string, object&gt;</c>：Native AOT 下 <c>object</c> 没有
/// 可用的序列化元数据，运行时会抛 <c>NotSupportedException</c>（AGENTS.md §6.1）。
/// </summary>
public sealed record EchoCommandResult
{
    [JsonPropertyName("ok")]
    public required bool Ok { get; init; }

    [JsonPropertyName("message")]
    public required string Message { get; init; }

    [JsonPropertyName("data")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EchoCommandData? Data { get; init; }
}

/// <summary><c>ping</c> 的 <c>data</c> 载荷。</summary>
public sealed record EchoCommandData
{
    [JsonPropertyName("configPath")]
    public required string ConfigPath { get; init; }
}

/// <summary>
/// echo 的 CLI 结果 JSON 上下文（05 §6.3）。显式登记全部用到的类型，满足 Native AOT 约束。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(EchoCommandResult))]
[JsonSerializable(typeof(EchoCommandData))]
public partial class EchoCommandJsonContext : JsonSerializerContext
{
}
