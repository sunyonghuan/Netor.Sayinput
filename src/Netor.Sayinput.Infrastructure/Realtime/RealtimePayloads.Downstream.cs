using System.Text.Json.Serialization;

namespace Netor.Sayinput.Infrastructure.Realtime;

// realtime 双工协议 v1 下行（Provider → 主程序）JSON 载荷。
// 字段依据 docs/参考资料/开发接口/语音供应商/05-realtime双工协议.md §4 帧表、
// capabilities 布尔 schema 与 Ready 示例、§6 关闭与版本错误示例。
// 线上格式：UTF-8 无 BOM、小驼峰（§3）；属性 PascalCase + [JsonPropertyName] 显式映射，
// 不依赖命名策略，序列化必须走 RealtimeJsonContext 源生成元数据（§8，AOT 兼容）。
// 0x92 OutputAudio 为二进制帧（AudioHeader + PCM），不经 JSON，不在本文件定义。

/// <summary>
/// 0x90 ProcessState（§3、§4）：进程级状态，无 sessionId。
/// state 取值：warming / ready / unavailable；启动先发 warming，完成发 ready，
/// 配置不可用发 unavailable。message 不得含配置值（§3）。
/// </summary>
public sealed record ProcessStatePayload
{
    /// <summary>进程状态：warming / ready / unavailable（§3）。</summary>
    [JsonPropertyName("state")]
    public required string State { get; init; }

    /// <summary>预热进度，可空；null 时省略。文档未定数值口径，待架构师确认。</summary>
    [JsonPropertyName("progress")]
    public double? Progress { get; init; }

    /// <summary>状态说明，可空；不得含配置值、密钥等敏感信息（§3）。</summary>
    [JsonPropertyName("message")]
    public string? Message { get; init; }
}

/// <summary>
/// Ready.capabilities（§4）：协商后的能力对象，四键均必填、均为布尔；未知键忽略。
/// 主程序只按此决定是否发送播放参考或回执，不猜测供应商行为。
/// </summary>
public sealed record RealtimeCapabilitiesPayload
{
    /// <summary>Provider 需要片段播放回执；true 时主程序按 §5 回送 PlaybackAck。</summary>
    [JsonPropertyName("playbackAck")]
    public required bool PlaybackAck { get; init; }

    /// <summary>Provider 需要实际播放参考帧；true 时主程序发送 PlaybackAudio；
    /// outputEnabled=false 时必须为 false（§4）。</summary>
    [JsonPropertyName("playbackReference")]
    public required bool PlaybackReference { get; init; }

    /// <summary>上游支持上行音频输入；true 时主程序可发送 InputAudio。</summary>
    [JsonPropertyName("inputAudio")]
    public required bool InputAudio { get; init; }

    /// <summary>上游支持下行音频输出；false 时设置页显示对应方向能力限制（§4）。</summary>
    [JsonPropertyName("outputAudio")]
    public required bool OutputAudio { get; init; }
}

/// <summary>
/// 0x91 Ready（§4）：会话建连完成。只有进程 ready 不等于上游会话 ready（§3）。
/// </summary>
public sealed record ReadyPayload
{
    /// <summary>会话标识：32 位小写十六进制（§2）。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>引擎标识，如 "qwen-realtime"（§4 Ready 示例）。</summary>
    [JsonPropertyName("engine")]
    public required string Engine { get; init; }

    /// <summary>协商后的能力对象，四键必填（§4）。</summary>
    [JsonPropertyName("capabilities")]
    public required RealtimeCapabilitiesPayload Capabilities { get; init; }
}

/// <summary>
/// 0x93 Caption（§4）：字幕。phase 为 partial / final；seq 在同一 response/turn
/// 从 0 递增；final 为完整终稿。text UTF-8 ≤32768 字节（§3），由接收方校验。
/// 没有字幕不影响音频；缺必要上游归属信息的字幕由 Provider 丢弃，不伪造 ID。
/// </summary>
public sealed record CaptionPayload
{
    /// <summary>会话标识。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>回复标识（r + 8 位十进制，§2）。</summary>
    [JsonPropertyName("responseId")]
    public required string ResponseId { get; init; }

    /// <summary>输出代次标识（t + 8 位十进制，§2）。</summary>
    [JsonPropertyName("turnId")]
    public required string TurnId { get; init; }

    /// <summary>字幕序号，同一 response/turn 内从 0 递增（§4）。</summary>
    [JsonPropertyName("seq")]
    public int Seq { get; init; }

    /// <summary>字幕阶段：partial / final（§4）。</summary>
    [JsonPropertyName("phase")]
    public required string Phase { get; init; }

    /// <summary>字幕文本，≤32768 字节（§3）；千问增量聚合为快照，MOSS 使用快照。</summary>
    [JsonPropertyName("text")]
    public required string Text { get; init; }
}

/// <summary>
/// 0x94 OutputInterrupted（§4、§5）：上游打断通知。主程序收到后立即使 response/turn
/// 失效，清待播并停止该输出，继续输入；迟到音频与 Caption 丢弃。
/// </summary>
public sealed record OutputInterruptedPayload
{
    /// <summary>会话标识。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>被打断的回复标识。</summary>
    [JsonPropertyName("responseId")]
    public required string ResponseId { get; init; }

    /// <summary>被打断的输出代次标识。</summary>
    [JsonPropertyName("turnId")]
    public required string TurnId { get; init; }

    /// <summary>打断原因；文档未枚举取值，按不透明字符串处理，待架构师确认。</summary>
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }
}

/// <summary>
/// 0x95 ResponseDone（§4）：一次模型回复结束。
/// </summary>
public sealed record ResponseDonePayload
{
    /// <summary>会话标识。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>结束的回复标识。</summary>
    [JsonPropertyName("responseId")]
    public required string ResponseId { get; init; }

    /// <summary>回复结束状态；文档未枚举取值，按不透明字符串处理，待架构师确认。</summary>
    [JsonPropertyName("status")]
    public required string Status { get; init; }
}

/// <summary>
/// 0x96 ToolCall（§4）：工具调用请求。arguments 必须是合法 JSON 对象文本；
/// 增量只在 Provider 内部聚合，仅完整事件上送。主程序验证会话、名称、参数、
/// 大小（UTF-8 ≤65536 字节，§3）、重复调用和超时。
/// </summary>
public sealed record ToolCallPayload
{
    /// <summary>会话标识。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>发起调用的回复标识。</summary>
    [JsonPropertyName("responseId")]
    public required string ResponseId { get; init; }

    /// <summary>调用标识：上游有 ID 时原样保留，否则 c + GUID N（§2）；
    /// 仅在同一 session 内按相等去重，不比较大小。</summary>
    [JsonPropertyName("callId")]
    public required string CallId { get; init; }

    /// <summary>工具名，≤128 字节（§3），须匹配 SessionOpen 声明的工具。</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>参数：合法 JSON 对象文本（字符串承载，非 JsonElement），≤65536 字节（§3、§4）。</summary>
    [JsonPropertyName("arguments")]
    public required string Arguments { get; init; }
}

/// <summary>
/// 0x97 Failed（§4、§6）：会话失败。code 使用实时码段 2001–2009（§4）；
/// message ≤200 字符。除协议/媒体解析失败外，Failed 后再发 Closed；
/// 缺少可解析 sessionId 时 sessionId 为 null（§6）。
/// </summary>
public sealed record FailedPayload
{
    /// <summary>会话标识，可空：无法解析 sessionId 时为 null（§6）。</summary>
    [JsonPropertyName("sessionId")]
    public string? SessionId { get; init; }

    /// <summary>实时错误码：2001 连接失败 … 2009 工具结果协议错误（§4）。</summary>
    [JsonPropertyName("code")]
    public int Code { get; init; }

    /// <summary>错误说明，≤200 字符（§4）；不得泄露密钥、音频或完整工具参数（§1）。</summary>
    [JsonPropertyName("message")]
    public required string Message { get; init; }

    /// <summary>是否可恢复；版本不兼容（2005）时为 false（§6）。</summary>
    [JsonPropertyName("recoverable")]
    public bool Recoverable { get; init; }
}

/// <summary>
/// 0x98 Closed（§4、§6）：会话终帧，之后不得再发该 session 的帧。
/// reason 取值：completed / aborted / failed / timeout / shutdown。
/// 只有在已获得合法 sessionId 后才能发送，否则 Provider 终止进程（§6）。
/// </summary>
public sealed record ClosedPayload
{
    /// <summary>会话标识。</summary>
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; init; }

    /// <summary>关闭原因：completed / aborted / failed / timeout / shutdown（§6）。</summary>
    [JsonPropertyName("reason")]
    public required string Reason { get; init; }

    /// <summary>上行输入丢弃帧计数（§5 丢最旧计数；字段名依 §6 示例）。</summary>
    [JsonPropertyName("inputDropped")]
    public long InputDropped { get; init; }

    /// <summary>下行输出丢弃帧计数（§5 丢最旧计数；字段名依 §6 示例）。</summary>
    [JsonPropertyName("outputDropped")]
    public long OutputDropped { get; init; }
}

/// <summary>
/// 0x99 Pong（§4）：协议规定载荷为空，与 <see cref="PingPayload"/> 对应；
/// 本类型仅为载荷类型体系完整性保留，不承载任何字段。首版不做周期保活与超时判死。
/// </summary>
public sealed record PongPayload;