namespace Netor.Sayinput.Domain.Speech;

/// <summary>
/// stdio 桥接帧类型（03 §4）。上行 <c>0x0x</c>，下行 <c>0x8x</c>，方向位由高半字节表达。
/// </summary>
public static class SpeechFrameType
{
    // 上行：主进程 → 子进程 stdin
    public const byte SessionStart = 0x01;
    public const byte AudioChunk = 0x02;
    public const byte SessionEnd = 0x03;
    public const byte Abort = 0x04;
    public const byte Ping = 0x05;

    // 下行：子进程 → 主进程 stdout
    public const byte ProcessState = 0x80;
    public const byte Ready = 0x81;
    public const byte Partial = 0x82;
    public const byte Final = 0x83;
    public const byte Failed = 0x84;
    public const byte Closed = 0x85;
    public const byte Pong = 0x86;

    /// <summary>协议版本（03 头部表）。不匹配回 <c>Failed(1005)</c>。</summary>
    public const int ProtocolVersion = 2;

    /// <summary>帧头长度：类型 1 字节 + 载荷长度 4 字节小端。</summary>
    public const int HeaderLength = 5;

    /// <summary>单帧载荷上限 1 MiB。超限即协议错误，不得尝试分配内存。</summary>
    public const int MaxFrameLength = 1024 * 1024;

    /// <summary>每帧固定 PCM 字节数：16000 × 40 / 1000 × 2 = 1280。</summary>
    public const int AudioChunkBytes = 1280;

    /// <summary>连续未知帧超过该值判协议错误（03 §3 硬性规则 2）。</summary>
    public const int MaxConsecutiveUnknownFrames = 100;

    /// <summary>是否上行帧（高半字节为 0）。</summary>
    public static bool IsUplink(byte type) => (type & 0xF0) == 0x00;

    /// <summary>是否下行帧（高半字节为 8）。</summary>
    public static bool IsDownlink(byte type) => (type & 0xF0) == 0x80;

    /// <summary>是否已知帧类型。</summary>
    public static bool IsKnown(byte type) => type
        is SessionStart or AudioChunk or SessionEnd or Abort or Ping
        or ProcessState or Ready or Partial or Final or Failed or Closed or Pong;
}
