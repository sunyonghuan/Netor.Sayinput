using System.Text.Json.Serialization;

namespace Netor.Sayinput.Domain.Speech;

/// <summary>
/// stdio 桥接载荷的 JSON 源生成上下文，满足 Native AOT 约束（AGENTS.md §6.1、04 §4.4）。
/// 全部载荷类型显式登记；禁止以压制 IL2026/IL3050 代替登记。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(SessionStartPayload))]
[JsonSerializable(typeof(SessionAudioDescriptor))]
[JsonSerializable(typeof(ProcessStatePayload))]
[JsonSerializable(typeof(ReadyPayload))]
[JsonSerializable(typeof(PartialPayload))]
[JsonSerializable(typeof(FinalPayload))]
[JsonSerializable(typeof(FailedPayload))]
[JsonSerializable(typeof(ClosedPayload))]
public partial class SpeechPayloadJsonContext : JsonSerializerContext
{
}
