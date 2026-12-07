using System.Text.Json.Serialization;

namespace Netor.Sayinput.Infrastructure.Realtime;

/// <summary>
/// realtime 双工协议 v1 专属源生成 JSON 上下文（05 §8）。
/// 所有 JSON DTO、数组根、工具描述、结果和可空字段必须在此显式登记；
/// 序列化/反序列化必须传本上下文的 <c>JsonTypeInfo</c>，禁止运行时反射，
/// 不压制 IL2026/IL3050（AGENTS §6.1，Native AOT 兼容）。
/// 字段名由各载荷的 [JsonPropertyName] 显式映射为小驼峰，不依赖命名策略。
/// 上行（0x10–0x18）与下行（0x90–0x99，PongPayload 等）载荷均在本文件登记；
/// 下行载荷类型定义见 RealtimePayloads.Downstream.cs。
/// </summary>
[JsonSourceGenerationOptions(
    // 可空字段为 null 时省略（§4：voiceId 缺失采用默认、instructions 可空）；
    // 接收方向按 §3「显式 null 不视为省略」处理，与本写出策略无关。
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SessionOpenPayload))]
[JsonSerializable(typeof(RealtimeInputAudioPayload))]
[JsonSerializable(typeof(RealtimeToolPayload))]
[JsonSerializable(typeof(List<RealtimeToolPayload>))]
[JsonSerializable(typeof(InputStatePayload))]
[JsonSerializable(typeof(ToolResultPayload))]
[JsonSerializable(typeof(RealtimeToolErrorPayload))]
[JsonSerializable(typeof(InterruptOutputPayload))]
[JsonSerializable(typeof(SessionClosePayload))]
[JsonSerializable(typeof(PlaybackAckPayload))]
[JsonSerializable(typeof(PingPayload))]
// —— 下行（Provider → 主程序，0x90–0x99）——
[JsonSerializable(typeof(ProcessStatePayload))]
[JsonSerializable(typeof(ReadyPayload))]
[JsonSerializable(typeof(RealtimeCapabilitiesPayload))]
[JsonSerializable(typeof(CaptionPayload))]
[JsonSerializable(typeof(OutputInterruptedPayload))]
[JsonSerializable(typeof(ResponseDonePayload))]
[JsonSerializable(typeof(ToolCallPayload))]
[JsonSerializable(typeof(FailedPayload))]
[JsonSerializable(typeof(ClosedPayload))]
[JsonSerializable(typeof(PongPayload))]
internal sealed partial class RealtimeJsonContext : JsonSerializerContext;
