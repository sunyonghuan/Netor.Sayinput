using System.Text.Json;
using System.Text.Json.Serialization;

namespace Netor.Sayinput.Infrastructure.Realtime;

// realtime 双工协议 v1 上行（主程序 → Provider）JSON 载荷。
// 字段依据 docs/参考资料/开发接口/语音供应商/05-realtime双工协议.md §4 帧表与 SessionOpen 详述、§5 播放回执。
// 线上格式：UTF-8 无 BOM、小驼峰（§3）；属性 PascalCase + [JsonPropertyName] 显式映射，
// 不依赖命名策略，序列化必须走 RealtimeJsonContext 源生成元数据（§8，AOT 兼容）。
// 下行（0x90–0x99）载荷由另一任务补充到 RealtimePayloads.Downstream.cs。

/// <summary>
/// 0x10 SessionOpen 的 inputAudio 声明（§4）：
/// 固定 16 kHz、单声道、pcm_s16le、20 ms；默认值即协议值，调用方不应改动。
/// </summary>
public sealed record RealtimeInputAudioPayload
{
    /// <summary>采样率，协议固定 16000。</summary>
    [JsonPropertyName("sampleRate")]
    public int SampleRate { get; init; } = 16000;

    /// <summary>声道数，协议固定 1。</summary>
    [JsonPropertyName("channels")]
    public int Channels { get; init; } = 1;

    /// <summary>采样格式，协议固定 "pcm_s16le"。</summary>
    [JsonPropertyName("format")]
    public string Format { get; init; } = "pcm_s16le";

    /// <summary>每帧时长（毫秒），协议固定 20。</summary>
    [JsonPropertyName("chunkMs")]
    public int ChunkMs { get; init; } = 20;
}

/// <summary>
/// SessionOpen.tools 中的供应商无关工具描述（§4）：{name, description, parameters}。
/// parameters 必须是 JSON 对象而非字符串，用 <see cref="JsonElement"/> 原样承载 JSON Schema；
/// name ≤128 字节，工具参数整体 UTF-8 ≤65536 字节（§3），由发送方校验。
/// </summary>
public sealed record RealtimeToolPayload
{
    /// <summary>工具名，≤128 字节，会话内唯一。</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>工具用途描述，供上游模型选择工具。</summary>
    [JsonPropertyName("description")]
    public required string Description { get; init; }

    /// <summary>JSON Schema 参数描述，必须是 JSON 对象（非字符串）。Provider 不修改默认或约束。</summary>
    [JsonPropertyName("parameters")]
    public JsonElement Parameters { get; init; }
}

/// <summary>
/// 0x10 SessionOpen（§4）：开启会话。protocolVersion 必须为 1，不匹配时 Provider 回
/// Failed(2005) + Closed(failed)（§6）。sessionId 为 32 位小写十六进制（§2）。
/// </summary>
public sealed record SessionOpenPayload
{
    /// <summary>实时协议版本，固定 1，独立于 ASR v2。</summary>
    [JsonPropertyName("protocolVersion")]
    public int ProtocolVersion { get; init; } = 1;

    /// <summary>会话标识：32 位小写十六进制，全局代次凭据，永不复用（§2）。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>上行音频格式声明，默认即协议固定值。</summary>
    [JsonPropertyName("inputAudio")]
    public RealtimeInputAudioPayload InputAudio { get; init; } = new();

    /// <summary>音色标识，不透明；null 时省略，采用 Provider 默认（§4）。</summary>
    [JsonPropertyName("voiceId")]
    public string? VoiceId { get; init; }

    /// <summary>是否允许下行音频输出，默认 true；false 时主程序不播放，Provider 不发 OutputAudio（§4）。
    /// 可空承载以区分「缺省/null → true」与「显式 false」：源生成反序列化会清零
    /// 未赋值属性的字段初始化器（dotnet/runtime#90089），bool 缺省会错误落到 false。</summary>
    [JsonPropertyName("outputEnabled")]
    public bool? OutputEnabled { get; init; }

    /// <summary>生效值：缺省或显式 null 均取协议默认 true；写出方向 null 按 WhenWritingNull 省略。</summary>
    [JsonIgnore]
    public bool OutputEnabledEffective => OutputEnabled ?? true;

    /// <summary>会话级指令，可空；null 时省略。</summary>
    [JsonPropertyName("instructions")]
    public string? Instructions { get; init; }

    /// <summary>工具描述对象数组，必填（无工具时为空数组）。</summary>
    [JsonPropertyName("tools")]
    public List<RealtimeToolPayload> Tools { get; init; } = [];
}

/// <summary>
/// 0x12 InputState（§4）：只控制输入方向开关，不结束会话；与 outputEnabled 相互独立。
/// </summary>
public sealed record InputStatePayload
{
    /// <summary>会话标识（控制 JSON 均携带 sessionId，§3）。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>是否允许上行输入音频。</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }
}

/// <summary>
/// ToolResult.error（§4）：success=false 时 code/message 必填。
/// </summary>
public sealed record RealtimeToolErrorPayload
{
    /// <summary>错误码。</summary>
    [JsonPropertyName("code")]
    public int Code { get; init; }

    /// <summary>错误说明。</summary>
    [JsonPropertyName("message")]
    public required string Message { get; init; }
}

/// <summary>
/// 0x13 ToolResult（§4）：结果必须绑定原 session/response/call（§2）。
/// output 为 UTF-8 JSON 文本（≤65536 字节，§3）；失败时 success=false 且 error 必填。
/// </summary>
public sealed record ToolResultPayload
{
    /// <summary>会话标识。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>发起调用的回复标识（r + 8 位十进制，§2）。</summary>
    [JsonPropertyName("responseId")]
    public required string ResponseId { get; init; }

    /// <summary>调用标识，原样回送 ToolCall.callId；仅按相等去重，不比较大小（§2）。</summary>
    [JsonPropertyName("callId")]
    public required string CallId { get; init; }

    /// <summary>工具是否执行成功。</summary>
    [JsonPropertyName("success")]
    public bool Success { get; init; }

    /// <summary>成功结果，UTF-8 JSON 文本；失败时为 null（省略）。</summary>
    [JsonPropertyName("output")]
    public string? Output { get; init; }

    /// <summary>失败信息；success=false 时必填，成功时为 null（省略）。</summary>
    [JsonPropertyName("error")]
    public RealtimeToolErrorPayload? Error { get; init; }
}

/// <summary>
/// 0x14 InterruptOutput（§4）：显式取消当前回复，非上游打断回显；
/// 映射千问 response.cancel（§5）。
/// </summary>
public sealed record InterruptOutputPayload
{
    /// <summary>会话标识。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>要取消的回复标识。</summary>
    [JsonPropertyName("responseId")]
    public required string ResponseId { get; init; }
}

/// <summary>
/// 0x15 SessionClose（§4、§6）：停止整个会话。
/// reason 取值：hangUp / stopped / modeChanged / shutdown。
/// </summary>
public sealed record SessionClosePayload
{
    /// <summary>会话标识。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>关闭原因：hangUp / stopped / modeChanged / shutdown（§6）。</summary>
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
}

/// <summary>
/// 0x16 PlaybackAck（§4、§5）：仅能力 playbackAck=true 时发送；只确认实际播放，不得伪造。
/// kind 取值：chunkCompleted / completed / stopped；
/// completed 与无未完片段的 stopped 用 chunkId=-1；
/// playedAudioMs 为实际交给设备播放的毫秒数，非 chunkCompleted/stopped 的 kind 填 0。
/// </summary>
public sealed record PlaybackAckPayload
{
    /// <summary>会话标识。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>回复标识。</summary>
    [JsonPropertyName("responseId")]
    public required string ResponseId { get; init; }

    /// <summary>输出代次标识（t + 8 位十进制，§2）。</summary>
    [JsonPropertyName("turnId")]
    public required string TurnId { get; init; }

    /// <summary>片段标识：无片段回执时 -1，否则非负（§2）。</summary>
    [JsonPropertyName("chunkId")]
    public long ChunkId { get; init; } = -1;

    /// <summary>回执类别：chunkCompleted / completed / stopped（§5）。</summary>
    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    /// <summary>实际播放毫秒数（按已播样本数换算取整）；其他 kind 填 0（§5）。</summary>
    [JsonPropertyName("playedAudioMs")]
    public int PlayedAudioMs { get; init; }
}

/// <summary>
/// 0x18 Ping（§4）：协议规定载荷为空，实际发送用
/// <see cref="RealtimeFrameCodec.EncodeEmpty"/>；本类型仅为载荷类型体系完整性保留，
/// 不承载任何字段。首版不做周期保活与超时判死。
/// </summary>
public sealed record PingPayload;
