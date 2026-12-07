using System.Buffers.Binary;
using System.Text;

namespace Netor.Sayinput.Infrastructure.Realtime;

/// <summary>
/// 解析出的音频帧标识（05 §4）。PCM 不复制，调用方用
/// <c>payload[frame.PcmOffset..(frame.PcmOffset + frame.PcmLength)]</c> 取原始 PCM。
/// </summary>
public readonly record struct RealtimeAudioFrame(
    string SessionId,
    string ResponseId,
    string TurnId,
    long ChunkId,
    int PcmOffset,
    int PcmLength);

/// <summary>
/// <see cref="RealtimeFrameCodec"/> 的音频帧部分（05 §4）。
/// 载荷布局：48 字节固定头（0：sessionId 32 字节 ASCII；32：UInt32 小端 responseId UTF-8 长度；
/// 36：UInt32 小端 turnId UTF-8 长度；40：Int64 小端 chunkId）+ responseId + turnId + PCM，无保留字节。
/// 校验按帧类型区分（05 §4）：
/// <list type="bullet">
/// <item>InputAudio：responseId / turnId 长度必须 0，chunkId 必须 -1，载荷总长恰 48+640。</item>
/// <item>OutputAudio / PlaybackAudio：responseId / turnId 长度各 1..128 字节，载荷总长 48+两 ID 字节数+960。</item>
/// </list>
/// 任何一项不符即协议错误：返回 <see cref="RealtimeFrameParseResult.ProtocolError"/>，
/// 调用方按发送方向终止通道（05 §3），不发 Failed / Closed。
/// </summary>
public static partial class RealtimeFrameCodec
{
    // 固定头内各字段偏移（05 §4）。
    private const int ResponseIdLengthOffset = 32;
    private const int TurnIdLengthOffset = 36;
    private const int ChunkIdOffset = 40;

    /// <summary>
    /// 校验并解析一个已完整读入的音频帧载荷。长度字段与实际载荷不符、sessionId 格式不符、
    /// PCM 长度不符一律协议错误（05 §4）。载荷已按帧头长度读满，因此不存在 NeedMoreData。
    /// </summary>
    public static RealtimeFrameParseResult TryParseAudioFrame(
        byte type,
        ReadOnlySpan<byte> payload,
        out RealtimeAudioFrame frame,
        out string? error)
    {
        frame = default;
        error = null;

        if (!RealtimeFrameType.IsAudioFrame(type))
        {
            error = $"类型 0x{type:X2} 不是音频帧";
            return RealtimeFrameParseResult.ProtocolError;
        }

        if (payload.Length < RealtimeFrameType.AudioHeaderLength)
        {
            error = $"音频载荷 {payload.Length} 字节不足固定头 {RealtimeFrameType.AudioHeaderLength} 字节";
            return RealtimeFrameParseResult.ProtocolError;
        }

        var sessionIdBytes = payload[..RealtimeFrameType.SessionIdLength];
        if (!IsValidSessionId(sessionIdBytes))
        {
            error = "sessionId 不是 32 位小写十六进制 ASCII";
            return RealtimeFrameParseResult.ProtocolError;
        }

        // 用 long 做长度运算，防止 UInt32 长度字段相加溢出后再比较。
        long responseIdLength = BinaryPrimitives.ReadUInt32LittleEndian(payload[ResponseIdLengthOffset..]);
        long turnIdLength = BinaryPrimitives.ReadUInt32LittleEndian(payload[TurnIdLengthOffset..]);
        var chunkId = BinaryPrimitives.ReadInt64LittleEndian(payload[ChunkIdOffset..]);
        long idsEnd = RealtimeFrameType.AudioHeaderLength + responseIdLength + turnIdLength;

        if (type == RealtimeFrameType.InputAudio)
        {
            // 上行：header 只有 sessionId（05 §4）。
            if (responseIdLength != 0 || turnIdLength != 0)
            {
                error = "InputAudio 的 responseId / turnId 长度必须为 0";
                return RealtimeFrameParseResult.ProtocolError;
            }

            if (chunkId != -1)
            {
                error = "InputAudio 的 chunkId 必须为 -1";
                return RealtimeFrameParseResult.ProtocolError;
            }

            if (payload.Length != RealtimeFrameType.AudioHeaderLength + RealtimeFrameType.InputPcmBytes)
            {
                error = $"InputAudio 载荷总长必须为 {RealtimeFrameType.AudioHeaderLength + RealtimeFrameType.InputPcmBytes}，实际 {payload.Length}";
                return RealtimeFrameParseResult.ProtocolError;
            }
        }
        else
        {
            // OutputAudio / PlaybackAudio：两 ID 各 1..128 字节（05 §4）。
            if (responseIdLength is < 1 or > RealtimeFrameType.MaxIdBytes
                || turnIdLength is < 1 or > RealtimeFrameType.MaxIdBytes)
            {
                error = $"OutputAudio / PlaybackAudio 的 responseId / turnId 长度必须各为 1..{RealtimeFrameType.MaxIdBytes} 字节";
                return RealtimeFrameParseResult.ProtocolError;
            }

            if (chunkId < -1)
            {
                error = "chunkId 只能为 -1 或非负";
                return RealtimeFrameParseResult.ProtocolError;
            }

            if (payload.Length != idsEnd + RealtimeFrameType.OutputPcmBytes)
            {
                error = $"音频载荷总长必须为 48+两 ID 字节数+{RealtimeFrameType.OutputPcmBytes}={idsEnd + RealtimeFrameType.OutputPcmBytes}，实际 {payload.Length}";
                return RealtimeFrameParseResult.ProtocolError;
            }
        }

        var responseIdBytes = payload.Slice(RealtimeFrameType.AudioHeaderLength, (int)responseIdLength);
        var turnIdBytes = payload.Slice(RealtimeFrameType.AudioHeaderLength + (int)responseIdLength, (int)turnIdLength);
        if (!IsVisibleAscii(responseIdBytes) || !IsVisibleAscii(turnIdBytes))
        {
            error = "responseId / turnId 必须为 ASCII 可见字符（05 §2）";
            return RealtimeFrameParseResult.ProtocolError;
        }

        frame = new RealtimeAudioFrame(
            Encoding.ASCII.GetString(sessionIdBytes),
            Encoding.ASCII.GetString(responseIdBytes),
            Encoding.ASCII.GetString(turnIdBytes),
            chunkId,
            (int)idsEnd,
            type == RealtimeFrameType.InputAudio ? RealtimeFrameType.InputPcmBytes : RealtimeFrameType.OutputPcmBytes);
        return RealtimeFrameParseResult.Success;
    }

    /// <summary>
    /// 编码上行 InputAudio 完整帧（含 5 字节帧头）：responseId / turnId 长度 0、chunkId=-1、PCM 恰 640 字节。
    /// 写侧参数非法属调用方错误，抛异常而非返回协议错误。
    /// </summary>
    public static byte[] EncodeInputAudio(string sessionId, ReadOnlySpan<byte> pcm)
    {
        ValidateSessionId(sessionId);
        if (pcm.Length != RealtimeFrameType.InputPcmBytes)
        {
            throw new ArgumentException($"InputAudio PCM 必须恰为 {RealtimeFrameType.InputPcmBytes} 字节，实际 {pcm.Length}", nameof(pcm));
        }

        var payload = new byte[RealtimeFrameType.AudioHeaderLength + RealtimeFrameType.InputPcmBytes];
        WriteAudioHeader(payload, sessionId, responseIdByteCount: 0, turnIdByteCount: 0, chunkId: -1);
        pcm.CopyTo(payload.AsSpan(RealtimeFrameType.AudioHeaderLength));
        return Encode(RealtimeFrameType.InputAudio, payload);
    }

    /// <summary>
    /// 编码下行 OutputAudio 或播放参考 PlaybackAudio 完整帧（含 5 字节帧头）：
    /// 两 ID 各 1..128 字节 ASCII 可见字符，chunkId 为 -1 或非负，PCM 恰 960 字节（05 §4）。
    /// </summary>
    public static byte[] EncodeOutputAudio(
        byte type,
        string sessionId,
        string responseId,
        string turnId,
        long chunkId,
        ReadOnlySpan<byte> pcm)
    {
        if (type is not (RealtimeFrameType.OutputAudio or RealtimeFrameType.PlaybackAudio))
        {
            throw new ArgumentException($"类型 0x{type:X2} 不是 OutputAudio / PlaybackAudio", nameof(type));
        }

        ValidateSessionId(sessionId);
        var responseIdBytes = ValidateId(responseId, nameof(responseId));
        var turnIdBytes = ValidateId(turnId, nameof(turnId));
        if (chunkId < -1)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkId), chunkId, "chunkId 只能为 -1 或非负");
        }

        if (pcm.Length != RealtimeFrameType.OutputPcmBytes)
        {
            throw new ArgumentException($"下行 PCM 必须恰为 {RealtimeFrameType.OutputPcmBytes} 字节，实际 {pcm.Length}", nameof(pcm));
        }

        var payload = new byte[RealtimeFrameType.AudioHeaderLength + responseIdBytes.Length + turnIdBytes.Length + RealtimeFrameType.OutputPcmBytes];
        WriteAudioHeader(payload, sessionId, responseIdBytes.Length, turnIdBytes.Length, chunkId);
        responseIdBytes.CopyTo(payload.AsSpan(RealtimeFrameType.AudioHeaderLength));
        turnIdBytes.CopyTo(payload.AsSpan(RealtimeFrameType.AudioHeaderLength + responseIdBytes.Length));
        pcm.CopyTo(payload.AsSpan(RealtimeFrameType.AudioHeaderLength + responseIdBytes.Length + turnIdBytes.Length));
        return Encode(type, payload);
    }

    /// <summary>写 48 字节音频固定头（05 §4 布局）。<paramref name="payload"/> 至少 48 字节。</summary>
    private static void WriteAudioHeader(
        Span<byte> payload,
        string sessionId,
        int responseIdByteCount,
        int turnIdByteCount,
        long chunkId)
    {
        Encoding.ASCII.GetBytes(sessionId, payload[..RealtimeFrameType.SessionIdLength]);
        BinaryPrimitives.WriteUInt32LittleEndian(payload[ResponseIdLengthOffset..], (uint)responseIdByteCount);
        BinaryPrimitives.WriteUInt32LittleEndian(payload[TurnIdLengthOffset..], (uint)turnIdByteCount);
        BinaryPrimitives.WriteInt64LittleEndian(payload[ChunkIdOffset..], chunkId);
    }

    /// <summary>sessionId 必须是 32 字节小写十六进制 ASCII（05 §2）。</summary>
    private static bool IsValidSessionId(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != RealtimeFrameType.SessionIdLength)
        {
            return false;
        }

        foreach (var b in bytes)
        {
            if (b is not ((>= (byte)'0' and <= (byte)'9') or (>= (byte)'a' and <= (byte)'f')))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>ID 必须是 ASCII 可见字符（0x21..0x7E，05 §2）；空 ID 由长度规则另行拒绝。</summary>
    private static bool IsVisibleAscii(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
        {
            if (b is < 0x21 or > 0x7E)
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateSessionId(string sessionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        if (sessionId.Length != RealtimeFrameType.SessionIdLength
            || !IsValidSessionId(Encoding.ASCII.GetBytes(sessionId)))
        {
            throw new ArgumentException("sessionId 必须是 32 位小写十六进制", nameof(sessionId));
        }
    }

    private static byte[] ValidateId(string id, string paramName)
    {
        ArgumentException.ThrowIfNullOrEmpty(id, paramName);
        if (!IsVisibleAscii(Encoding.ASCII.GetBytes(id)))
        {
            throw new ArgumentException("ID 必须为 ASCII 可见字符", paramName);
        }

        var bytes = Encoding.UTF8.GetBytes(id);
        if (bytes.Length is < 1 or > RealtimeFrameType.MaxIdBytes)
        {
            throw new ArgumentException($"ID UTF-8 字节数必须为 1..{RealtimeFrameType.MaxIdBytes}", paramName);
        }

        return bytes;
    }
}