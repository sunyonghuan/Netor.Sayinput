using System.Text.Json;
using System.Text.Json.Serialization;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// manifest 与 provider 配置的 JSON 源生成上下文，满足 Native AOT 约束（AGENTS.md §6.1）。
/// **全部嵌套类型必须显式登记**：<see cref="ManifestJson"/> 及其子对象、以及配置用的扁平 map。
/// 禁止以 <c>UnconditionalSuppressMessage</c> 压制 IL2026/IL3050 代替登记。
/// 可见性为 internal：登记的类型是内部实现细节，不对外暴露 manifest 原文模型。
/// </summary>
 [JsonSourceGenerationOptions(
     PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
     DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    AllowTrailingCommas = false,
    WriteIndented = false)]
[JsonSerializable(typeof(ManifestJson))]
[JsonSerializable(typeof(ManifestRuntimeJson))]
[JsonSerializable(typeof(ManifestCapabilitiesJson))]
[JsonSerializable(typeof(ManifestAudioJson))]
[JsonSerializable(typeof(ManifestFieldJson))]
[JsonSerializable(typeof(ManifestConstraintsJson))]
[JsonSerializable(typeof(ManifestChoicesJson))]
[JsonSerializable(typeof(ManifestEnumOptionJson))]
[JsonSerializable(typeof(ManifestCommandJson))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
// 配置值的装箱类型：ProviderConfigBinder 只用下面这些强类型构造 JsonElement，
// 因而运行期不需要反射序列化。新增字段类型时必须在这里同步登记。
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(string[]))]
internal partial class ProviderJsonContext : JsonSerializerContext
{
}

/// <summary>manifest 顶层（05 §3.1）。未知键经 <c>extensionData</c> 保留。</summary>
internal sealed class ManifestJson
{
    public int ManifestVersion { get; set; }

    public string? Id { get; set; }

    public string? Name { get; set; }

    public string? Description { get; set; }

    public string? Version { get; set; }

    public string? Slot { get; set; }

    /// <summary>realtime 双工协议版本（当前为 1）；仅 slot=realtime 时必填。</summary>
    [JsonPropertyName("realtimeProtocolVersion")]
    public int? RealtimeProtocolVersion { get; set; }

    public List<ManifestRuntimeJson>? Runtimes { get; set; }

    public ManifestCapabilitiesJson? Capabilities { get; set; }

    public List<ManifestFieldJson>? Fields { get; set; }

    public List<ManifestCommandJson>? Commands { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary><c>runtimes[]</c>（05 §3.2）。</summary>
internal sealed class ManifestRuntimeJson
{
    public string? Rid { get; set; }

    public string? Entry { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary><c>capabilities</c>（05 §4）。</summary>
internal sealed class ManifestCapabilitiesJson
{
    public string? Partial { get; set; }

    public bool? Streaming { get; set; }

    public ManifestAudioJson? Audio { get; set; }

    public List<string>? Languages { get; set; }

    /// <summary>是否支持实时双工对话（仅 slot=realtime）。</summary>
    [JsonPropertyName("duplex")]
    public bool? Duplex { get; set; }

    /// <summary>是否支持实时字幕（仅 slot=realtime）。</summary>
    [JsonPropertyName("subtitles")]
    public bool? Subtitles { get; set; }

    /// <summary>是否支持用户打断（仅 slot=realtime）。</summary>
    [JsonPropertyName("interruption")]
    public bool? Interruption { get; set; }

    /// <summary>是否支持工具调用（仅 slot=realtime）。</summary>
    [JsonPropertyName("toolCalls")]
    public bool? ToolCalls { get; set; }

    /// <summary>上行音频参数（sampleRate/channels/chunkMs），复用 audio 子类型（仅 slot=realtime）。</summary>
    [JsonPropertyName("upstreamAudio")]
    public ManifestAudioJson? UpstreamAudio { get; set; }

    /// <summary>下行音频播放方式（仅 slot=realtime）。</summary>
    [JsonPropertyName("downstreamPlayback")]
    public string? DownstreamPlayback { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary><c>capabilities.audio</c>（05 §4）。</summary>
internal sealed class ManifestAudioJson
{
    public int? SampleRate { get; set; }

    public int? Channels { get; set; }

    public int? ChunkMs { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary><c>fields[]</c>（05 §5.1）。</summary>
internal sealed class ManifestFieldJson
{
    public string? Key { get; set; }

    public string? Label { get; set; }

    public string? Type { get; set; }

    public string? Group { get; set; }

    public int? Order { get; set; }

    public bool? Required { get; set; }

    public JsonElement? Default { get; set; }

    public string? Placeholder { get; set; }

    public string? Help { get; set; }

    public bool? Advanced { get; set; }

    public ManifestConstraintsJson? Constraints { get; set; }

    public ManifestChoicesJson? Choices { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary><c>fields[].constraints</c>（05 §5.3）。</summary>
internal sealed class ManifestConstraintsJson
{
    public string? Pattern { get; set; }

    public int? MinLength { get; set; }

    public int? MaxLength { get; set; }

    public long? Min { get; set; }

    public long? Max { get; set; }

    public List<ManifestEnumOptionJson>? Options { get; set; }

    public string? ItemPattern { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary><c>constraints.options[]</c>（05 §5.3）。</summary>
internal sealed class ManifestEnumOptionJson
{
    public string? Value { get; set; }

    public string? Label { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary><c>fields[].choices</c>（05 §5.5）：候选值由命令实时提供。</summary>
internal sealed class ManifestChoicesJson
{
    public string? Command { get; set; }

    public string? Label { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

/// <summary><c>commands[]</c>（05 §6.1）。</summary>
internal sealed class ManifestCommandJson
{
    public string? Name { get; set; }

    public string? Label { get; set; }

    public string? Description { get; set; }

    /// <summary>图标名（05 §6.1），取值由 <see cref="ProviderCommandIcons"/> 约束。</summary>
    public string? Icon { get; set; }


    public int? TimeoutMs { get; set; }

    public string? Progress { get; set; }

    public bool? ShowOutput { get; set; }

    /// <summary>args 为字符串数组：字面参数或 {value} 占位符；JsonElement 承载，消费方按需 GetString。</summary>
    public List<JsonElement>? Args { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
