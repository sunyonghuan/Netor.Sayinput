namespace Netor.Sayinput.Infrastructure.Realtime;

/// <summary>
/// realtime 双工协议 v1 帧类型与常量（05-realtime双工协议 §3–§4）。
/// 上行 <c>0x1x</c>（主程序 → Provider stdin），下行 <c>0x9x</c>（Provider stdout → 主程序），
/// 方向由高半字节表达。号段与 ASR v2（<c>0x0x</c> / <c>0x8x</c>）不重叠，解析器独立、不复用。
/// </summary>
public static class RealtimeFrameType
{
    // 上行：主程序 → Provider stdin（05 §4 帧类型表）
    public const byte SessionOpen = 0x10;
    public const byte InputAudio = 0x11;
    public const byte InputState = 0x12;
    public const byte ToolResult = 0x13;
    public const byte InterruptOutput = 0x14;
    public const byte SessionClose = 0x15;
    /// <summary>已废弃（播放归属移交 Provider，05 §4）：类型号保留不复用，禁止收发；收到按未知帧处置。</summary>
    public const byte PlaybackAck = 0x16;

    /// <summary>已废弃（播放归属移交 Provider，05 §4）：类型号保留不复用，禁止收发；收到按未知帧处置。</summary>
    public const byte PlaybackAudio = 0x17;
    public const byte Ping = 0x18;

    // 下行：Provider stdout → 主程序（05 §4 帧类型表）
    public const byte ProcessState = 0x90;
    public const byte Ready = 0x91;
    /// <summary>已废弃（下行 PCM 退出 IPC，05 §4）：类型号保留不复用，禁止收发；收到按未知帧处置。</summary>
    public const byte OutputAudio = 0x92;
    public const byte Caption = 0x93;
    public const byte OutputInterrupted = 0x94;
    public const byte ResponseDone = 0x95;
    public const byte ToolCall = 0x96;
    public const byte Failed = 0x97;
    public const byte Closed = 0x98;
    public const byte Pong = 0x99;

    /// <summary>协议版本（05 §3 头部表）。不匹配回 <c>Failed(2005)</c> 后 <c>Closed(failed)</c>。</summary>
    public const int ProtocolVersion = 1;

    /// <summary>帧头长度：类型 1 字节 + 载荷长度 UInt32 小端 4 字节（05 §3）。</summary>
    public const int HeaderLength = 5;

    /// <summary>单帧载荷上限 1 MiB（05 §3）。先验证再分配，超限即协议错误、终止通道。</summary>
    public const int MaxFrameLength = 1024 * 1024;

    /// <summary>连续未知帧超过该值判协议错误（05 §3）。未知类型本身跳过载荷。</summary>
    public const int MaxConsecutiveUnknownFrames = 100;

    /// <summary>音频固定头长度：sessionId 32 + responseId 长度 4 + turnId 长度 4 + chunkId 8（05 §4）。</summary>
    public const int AudioHeaderLength = 48;

    /// <summary>sessionId 固定 32 字节小写十六进制 ASCII（05 §2 / §4）。</summary>
    public const int SessionIdLength = 32;

    /// <summary>responseId / turnId 的 UTF-8 字节数上限（05 §2 / §3 限制表）。</summary>
    public const int MaxIdBytes = 128;

    /// <summary>上行 PCM 固定字节数：16000 Hz × 20 ms × 2 字节 = 640（05 §3）。</summary>
    public const int InputPcmBytes = 640;

    /// <summary>是否上行帧（高半字节为 1）。</summary>
    public static bool IsUplink(byte type) => (type & 0xF0) == 0x10;

    /// <summary>是否下行帧（高半字节为 9）。</summary>
    public static bool IsDownlink(byte type) => (type & 0xF0) == 0x90;

    /// <summary>是否已知帧类型。未知帧跳过载荷，连续超过上限才判协议错误。
    /// 已废弃的 0x92 / 0x16 / 0x17 不在已知集合内，收到按未知帧处置（05 §3–§4）。</summary>
    public static bool IsKnown(byte type) => type
        is SessionOpen or InputAudio or InputState or ToolResult or InterruptOutput
        or SessionClose or Ping
        or ProcessState or Ready or Caption or OutputInterrupted
        or ResponseDone or ToolCall or Failed or Closed or Pong;

    /// <summary>是否二进制音频帧（48 字节固定头 + ID + PCM，而非 JSON 载荷）。IPC 上仅上行 InputAudio。</summary>
    public static bool IsAudioFrame(byte type) => type is InputAudio;
}