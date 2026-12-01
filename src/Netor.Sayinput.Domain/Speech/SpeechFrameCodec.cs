using System.Buffers.Binary;

namespace Netor.Sayinput.Domain.Speech;

/// <summary>
/// 帧头编解码（03 §3）：1 字节类型 + 4 字节小端载荷长度。纯逻辑，无 IO。
/// 读侧不信任 <c>length</c>，超限立即拒收，不尝试分配内存。
/// </summary>
public static class SpeechFrameCodec
{
    /// <summary>写入完整帧到 <paramref name="destination"/>；需要 <c>HeaderLength + payload.Length</c> 字节。</summary>
    public static void WriteFrame(Span<byte> destination, byte type, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > SpeechFrameType.MaxFrameLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(payload),
                payload.Length,
                $"帧载荷超过上限 {SpeechFrameType.MaxFrameLength} 字节");
        }

        var required = SpeechFrameType.HeaderLength + payload.Length;
        if (destination.Length < required)
        {
            throw new ArgumentException($"目标缓冲至少需要 {required} 字节，实际 {destination.Length}", nameof(destination));
        }

        destination[0] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(destination[1..], (uint)payload.Length);
        payload.CopyTo(destination[SpeechFrameType.HeaderLength..]);
    }

    /// <summary>分配并写入一帧，返回新数组。上行帧数量有限，允许小分配。</summary>
    public static byte[] Encode(byte type, ReadOnlySpan<byte> payload)
    {
        var buffer = new byte[SpeechFrameType.HeaderLength + payload.Length];
        WriteFrame(buffer, type, payload);
        return buffer;
    }

    /// <summary>编码空载荷帧（Ping / Pong / SessionEnd / Abort）。</summary>
    public static byte[] EncodeEmpty(byte type) => Encode(type, ReadOnlySpan<byte>.Empty);

    /// <summary>
    /// 解析帧头。返回 false 表示头不完整；载荷长度超限时抛 <see cref="SpeechProtocolException"/>。
    /// </summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> header, out byte type, out int payloadLength)
    {
        type = 0;
        payloadLength = 0;

        if (header.Length < SpeechFrameType.HeaderLength)
        {
            return false;
        }

        type = header[0];
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header[1..]);

        if (length > SpeechFrameType.MaxFrameLength)
        {
            throw new SpeechProtocolException(
                $"帧载荷长度 {length} 超过上限 {SpeechFrameType.MaxFrameLength}，无法分配");
        }

        payloadLength = (int)length;
        return true;
    }
}

/// <summary>协议层错误：帧头非法、方向位不符、连续未知帧超限等。出现即终止通道。</summary>
public sealed class SpeechProtocolException : Exception
{
    public SpeechProtocolException(string message) : base(message)
    {
    }

    public SpeechProtocolException(string message, Exception inner) : base(message, inner)
    {
    }
}
