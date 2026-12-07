using System.Buffers.Binary;

namespace Netor.Sayinput.Infrastructure.Realtime;

/// <summary>
/// 帧解析结果。<see cref="NeedMoreData"/> 仅表示字节不足、继续读流；
/// <see cref="ProtocolError"/> 表示协议错误，调用方按发送方向终止通道（05 §3），
/// 不再发送 Failed / Closed。
/// </summary>
public enum RealtimeFrameParseResult
{
    /// <summary>缓冲不足一个完整头，等待更多字节。</summary>
    NeedMoreData,

    /// <summary>解析成功。</summary>
    Success,

    /// <summary>协议错误：超限、截断、非法载荷。终止通道。</summary>
    ProtocolError,
}

/// <summary>
/// realtime 双工协议 v1 帧头编解码（05 §3）：1 字节类型 + 4 字节小端载荷长度，长度只含载荷。
/// 纯逻辑，无 IO；读循环须自行填满头部和载荷，一次 read 不等于一帧。
/// 注意：与 Domain/Speech 的 ASR v2 帧层号段不同，本类独立实现，不复用其解析器。
/// 读侧不信任 length，先验证上限再分配；超限返回 <see cref="RealtimeFrameParseResult.ProtocolError"/>。
/// 音频帧（48 字节固定头 + ID + PCM）的编解码见 RealtimeFrameCodec.Audio.cs。
/// </summary>
public static partial class RealtimeFrameCodec
{
    /// <summary>写入完整帧到 <paramref name="destination"/>；需要 <c>HeaderLength + payload.Length</c> 字节。</summary>
    public static void WriteFrame(Span<byte> destination, byte type, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > RealtimeFrameType.MaxFrameLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(payload),
                payload.Length,
                $"帧载荷超过上限 {RealtimeFrameType.MaxFrameLength} 字节");
        }

        var required = RealtimeFrameType.HeaderLength + payload.Length;
        if (destination.Length < required)
        {
            throw new ArgumentException($"目标缓冲至少需要 {required} 字节，实际 {destination.Length}", nameof(destination));
        }

        destination[0] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(destination[1..], (uint)payload.Length);
        payload.CopyTo(destination[RealtimeFrameType.HeaderLength..]);
    }

    /// <summary>分配并写入一帧，返回新数组。写侧超限属调用方错误，直接抛异常。</summary>
    public static byte[] Encode(byte type, ReadOnlySpan<byte> payload)
    {
        var buffer = new byte[RealtimeFrameType.HeaderLength + payload.Length];
        WriteFrame(buffer, type, payload);
        return buffer;
    }

    /// <summary>编码空载荷帧（Ping / Pong，05 §4）。</summary>
    public static byte[] EncodeEmpty(byte type) => Encode(type, ReadOnlySpan<byte>.Empty);

    /// <summary>
    /// 解析 5 字节帧头（05 §3）。缓冲不足返回 <see cref="RealtimeFrameParseResult.NeedMoreData"/>；
    /// 载荷长度超过 <see cref="RealtimeFrameType.MaxFrameLength"/> 返回
    /// <see cref="RealtimeFrameParseResult.ProtocolError"/>，调用方不得据此分配内存，
    /// 按发送方向终止通道，不发 Failed / Closed。
    /// </summary>
    public static RealtimeFrameParseResult TryReadHeader(
        ReadOnlySpan<byte> header,
        out byte type,
        out int payloadLength,
        out string? error)
    {
        type = 0;
        payloadLength = 0;
        error = null;

        if (header.Length < RealtimeFrameType.HeaderLength)
        {
            return RealtimeFrameParseResult.NeedMoreData;
        }

        type = header[0];
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header[1..]);

        // 先验证再分配（05 §3）：超限帧头直接判协议错误。
        if (length > RealtimeFrameType.MaxFrameLength)
        {
            error = $"帧载荷长度 {length} 超过上限 {RealtimeFrameType.MaxFrameLength}，终止通道";
            return RealtimeFrameParseResult.ProtocolError;
        }

        payloadLength = (int)length;
        return RealtimeFrameParseResult.Success;
    }
}