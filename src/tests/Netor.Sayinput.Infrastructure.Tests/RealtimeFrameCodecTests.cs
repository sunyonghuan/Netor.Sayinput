using System.Buffers.Binary;
using System.Text;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// realtime 双工协议 v1 帧编解码（05 §3–§4）。纯逻辑测试，不开管道、不起子进程。
/// 覆盖帧头往返、长度上限先验证再分配、音频帧头校验与未知类型拒绝。
/// </summary>
[TestClass]
public sealed class RealtimeFrameCodecTests
{
    /// <summary>合法 sessionId：32 位小写十六进制 ASCII（05 §2）。</summary>
    private const string SessionId = "0123456789abcdef0123456789abcdef";

    // ---------- 帧类型常量（05 §4 帧类型表） ----------
    [TestMethod]
    public void FrameTypeConstants_MatchProtocolV1()
    {
        // 数组对照而非逐条常量断言：MSTEST0025/0032 禁止编译期常量比较，语义仍为锁定协议 v1 字节值。
        byte[] actualUplink =
        [
            RealtimeFrameType.SessionOpen, RealtimeFrameType.InputAudio, RealtimeFrameType.InputState,
            RealtimeFrameType.ToolResult, RealtimeFrameType.InterruptOutput, RealtimeFrameType.SessionClose,
            RealtimeFrameType.PlaybackAck, RealtimeFrameType.PlaybackAudio, RealtimeFrameType.Ping,
        ];
        byte[] expectedUplink = [0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18];
        CollectionAssert.AreEqual(expectedUplink, actualUplink, "上行帧类型字节值必须与 05 §4 帧类型表一致");

        byte[] actualDownlink =
        [
            RealtimeFrameType.ProcessState, RealtimeFrameType.Ready, RealtimeFrameType.OutputAudio,
            RealtimeFrameType.Caption, RealtimeFrameType.OutputInterrupted, RealtimeFrameType.ResponseDone,
            RealtimeFrameType.ToolCall, RealtimeFrameType.Failed, RealtimeFrameType.Closed, RealtimeFrameType.Pong,
        ];
        byte[] expectedDownlink = [0x90, 0x91, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99];
        CollectionAssert.AreEqual(expectedDownlink, actualDownlink, "下行帧类型字节值必须与 05 §4 帧类型表一致");

        int[] actualConstants =
        [
            RealtimeFrameType.ProtocolVersion, RealtimeFrameType.HeaderLength, RealtimeFrameType.MaxFrameLength,
            RealtimeFrameType.AudioHeaderLength, RealtimeFrameType.SessionIdLength, RealtimeFrameType.MaxIdBytes,
            RealtimeFrameType.InputPcmBytes, RealtimeFrameType.OutputPcmBytes,
        ];
        int[] expectedConstants = [1, 5, 1024 * 1024, 48, 32, 128, 640, 960];
        CollectionAssert.AreEqual(expectedConstants, actualConstants, "协议常量必须与 05 §3–§4 一致");
    }

    // ---------- 帧头往返（05 §3） ----------
    [TestMethod]
    public void WriteFrame_ThenTryReadHeader_RoundtripsTypeAndLittleEndianLength()
    {
        // 多种类型与载荷长度：0、小载荷、多字节长度（验证小端序）。
        (byte Type, int Length)[] cases =
        [
            (RealtimeFrameType.SessionOpen, 0),
            (RealtimeFrameType.InputAudio, 688),
            (RealtimeFrameType.Caption, 0x0102),
            (RealtimeFrameType.Pong, 0),
        ];

        foreach (var (type, length) in cases)
        {
            var payload = new byte[length];
            payload.AsSpan().Fill(0xAB);
            var buffer = new byte[RealtimeFrameType.HeaderLength + length];
            RealtimeFrameCodec.WriteFrame(buffer, type, payload);

            // 手工核对字节布局：1 字节类型 + 4 字节小端长度，长度只含载荷。
            Assert.AreEqual(type, buffer[0]);
            Assert.AreEqual((byte)(length & 0xFF), buffer[1]);
            Assert.AreEqual((byte)((length >> 8) & 0xFF), buffer[2]);
            Assert.AreEqual((byte)((length >> 16) & 0xFF), buffer[3]);
            Assert.AreEqual((byte)((length >> 24) & 0xFF), buffer[4]);
            CollectionAssert.AreEqual(payload, buffer[RealtimeFrameType.HeaderLength..]);

            var result = RealtimeFrameCodec.TryReadHeader(buffer, out var readType, out var readLength, out var error);
            Assert.AreEqual(RealtimeFrameParseResult.Success, result);
            Assert.AreEqual(type, readType);
            Assert.AreEqual(length, readLength);
            Assert.IsNull(error);
        }
    }

    [TestMethod]
    public void EncodeEmpty_ProducesFiveByteZeroLengthFrame()
    {
        var frame = RealtimeFrameCodec.EncodeEmpty(RealtimeFrameType.Ping);
        Assert.AreEqual(RealtimeFrameType.HeaderLength, frame.Length);
        Assert.AreEqual(RealtimeFrameType.Ping, frame[0]);
        Assert.AreEqual(0u, BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(1)));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(4)]
    public void TryReadHeader_WhenHeaderIncomplete_ReturnsNeedMoreData(int available)
    {
        var result = RealtimeFrameCodec.TryReadHeader(
            new byte[available], out _, out var payloadLength, out var error);
        Assert.AreEqual(RealtimeFrameParseResult.NeedMoreData, result);
        Assert.AreEqual(0, payloadLength);
        Assert.IsNull(error);
    }

    // ---------- 长度上限：先验证再分配（05 §3） ----------
    [TestMethod]
    public void TryReadHeader_AtMaxLength_Succeeds()
    {
        // 恰好 1 MiB 上限：只构造 5 字节帧头，不分配载荷。
        var header = BuildHeader(RealtimeFrameType.OutputAudio, (uint)RealtimeFrameType.MaxFrameLength);
        var result = RealtimeFrameCodec.TryReadHeader(header, out _, out var payloadLength, out var error);
        Assert.AreEqual(RealtimeFrameParseResult.Success, result);
        Assert.AreEqual(RealtimeFrameType.MaxFrameLength, payloadLength);
        Assert.IsNull(error);
    }

    [TestMethod]
    [DataRow((uint)(RealtimeFrameType.MaxFrameLength + 1))]
    [DataRow(0x7FFFFFFFu)]
    [DataRow(uint.MaxValue)]
    public void TryReadHeader_OverMaxLength_ReturnsProtocolErrorWithoutLength(uint length)
    {
        // 超限帧头直接判协议错误，payloadLength 保持 0，调用方不得据此分配内存（无 OOM 路径）。
        var header = BuildHeader(RealtimeFrameType.OutputAudio, length);
        var result = RealtimeFrameCodec.TryReadHeader(header, out _, out var payloadLength, out var error);
        Assert.AreEqual(RealtimeFrameParseResult.ProtocolError, result);
        Assert.AreEqual(0, payloadLength);
        Assert.IsNotNull(error);
    }

    [TestMethod]
    public void WriteFrame_WhenPayloadOverLimit_Throws()
    {
        // 写侧超限属调用方错误，抛异常而非协议错误。
        var payload = new byte[RealtimeFrameType.MaxFrameLength + 1];
        var destination = new byte[RealtimeFrameType.HeaderLength + payload.Length];
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => RealtimeFrameCodec.WriteFrame(destination, RealtimeFrameType.Caption, payload));
    }

    [TestMethod]
    public void WriteFrame_WhenDestinationTooSmall_Throws()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => RealtimeFrameCodec.WriteFrame(new byte[5], RealtimeFrameType.Ping, new byte[1]));
    }

    // ---------- InputAudio 头校验（05 §4：ID 长度 0、chunkId=-1、载荷恰 48+640） ----------
    [TestMethod]
    public void EncodeInputAudio_ThenParse_RoundtripsPcm()
    {
        var pcm = BuildPcm(RealtimeFrameType.InputPcmBytes);
        var frameBytes = RealtimeFrameCodec.EncodeInputAudio(SessionId, pcm);

        Assert.AreEqual(RealtimeFrameParseResult.Success,
            RealtimeFrameCodec.TryReadHeader(frameBytes, out var type, out var length, out _));
        Assert.AreEqual(RealtimeFrameType.InputAudio, type);
        Assert.AreEqual(48 + 640, length);

        var result = RealtimeFrameCodec.TryParseAudioFrame(
            type, frameBytes.AsSpan(RealtimeFrameType.HeaderLength), out var frame, out var error);
        Assert.AreEqual(RealtimeFrameParseResult.Success, result);
        Assert.IsNull(error);
        Assert.AreEqual(SessionId, frame.SessionId);
        Assert.AreEqual(string.Empty, frame.ResponseId);
        Assert.AreEqual(string.Empty, frame.TurnId);
        Assert.AreEqual(-1L, frame.ChunkId);
        Assert.AreEqual(48, frame.PcmOffset);
        Assert.AreEqual(640, frame.PcmLength);
        CollectionAssert.AreEqual(pcm,
            frameBytes[(RealtimeFrameType.HeaderLength + frame.PcmOffset)..][..frame.PcmLength]);
    }

    [TestMethod]
    public void TryParseAudioFrame_InputAudio_RejectsNonZeroResponseIdLength()
    {
        var payload = BuildAudioPayload(1, 0, -1, 48 + 1 + 640);
        AssertProtocolError(RealtimeFrameType.InputAudio, payload);
    }

    [TestMethod]
    public void TryParseAudioFrame_InputAudio_RejectsNonZeroTurnIdLength()
    {
        var payload = BuildAudioPayload(0, 1, -1, 48 + 1 + 640);
        AssertProtocolError(RealtimeFrameType.InputAudio, payload);
    }

    [TestMethod]
    [DataRow(0L)]
    [DataRow(1L)]
    [DataRow(-2L)]
    public void TryParseAudioFrame_InputAudio_RejectsChunkIdOtherThanMinusOne(long chunkId)
    {
        var payload = BuildAudioPayload(0, 0, chunkId, 48 + 640);
        AssertProtocolError(RealtimeFrameType.InputAudio, payload);
    }

    [TestMethod]
    [DataRow(48 + 640 - 1)]
    [DataRow(48 + 640 + 1)]
    public void TryParseAudioFrame_InputAudio_RejectsWrongPayloadLength(int totalLength)
    {
        var payload = BuildAudioPayload(0, 0, -1, totalLength);
        AssertProtocolError(RealtimeFrameType.InputAudio, payload);
    }

    // ---------- OutputAudio / PlaybackAudio 头校验（05 §4：ID 各 1..128、载荷 48+ID+960） ----------
    [TestMethod]
    [DataRow(RealtimeFrameType.OutputAudio, 0, false)]
    [DataRow(RealtimeFrameType.OutputAudio, 1, true)]
    [DataRow(RealtimeFrameType.OutputAudio, 128, true)]
    [DataRow(RealtimeFrameType.OutputAudio, 129, false)]
    [DataRow(RealtimeFrameType.PlaybackAudio, 0, false)]
    [DataRow(RealtimeFrameType.PlaybackAudio, 1, true)]
    [DataRow(RealtimeFrameType.PlaybackAudio, 128, true)]
    [DataRow(RealtimeFrameType.PlaybackAudio, 129, false)]
    public void TryParseAudioFrame_Output_ResponseIdLengthBoundaries(byte type, int idLength, bool shouldSucceed)
    {
        // 载荷总长按声明长度构造，确保只触发 ID 长度规则本身。
        var payload = BuildAudioPayload((uint)idLength, 1, 0, 48 + idLength + 1 + 960);
        AssertParseOutcome(type, payload, shouldSucceed);
    }

    [TestMethod]
    [DataRow(RealtimeFrameType.OutputAudio, 0, false)]
    [DataRow(RealtimeFrameType.OutputAudio, 1, true)]
    [DataRow(RealtimeFrameType.OutputAudio, 128, true)]
    [DataRow(RealtimeFrameType.OutputAudio, 129, false)]
    [DataRow(RealtimeFrameType.PlaybackAudio, 0, false)]
    [DataRow(RealtimeFrameType.PlaybackAudio, 1, true)]
    [DataRow(RealtimeFrameType.PlaybackAudio, 128, true)]
    [DataRow(RealtimeFrameType.PlaybackAudio, 129, false)]
    public void TryParseAudioFrame_Output_TurnIdLengthBoundaries(byte type, int idLength, bool shouldSucceed)
    {
        var payload = BuildAudioPayload(1, (uint)idLength, 0, 48 + 1 + idLength + 960);
        AssertParseOutcome(type, payload, shouldSucceed);
    }

    [TestMethod]
    [DataRow(48 + 2 + 960 - 1)]
    [DataRow(48 + 2 + 960 + 1)]
    public void TryParseAudioFrame_Output_RejectsWrongTotalLength(int totalLength)
    {
        // 两 ID 各 1 字节，总长必须恰为 48+2+960，多一字节少一字节都拒绝。
        var payload = BuildAudioPayload(1, 1, 0, totalLength);
        AssertProtocolError(RealtimeFrameType.OutputAudio, payload);
    }

    [TestMethod]
    public void TryParseAudioFrame_Output_RejectsChunkIdBelowMinusOne()
    {
        var payload = BuildAudioPayload(1, 1, -2, 48 + 2 + 960);
        AssertProtocolError(RealtimeFrameType.PlaybackAudio, payload);
    }

    [TestMethod]
    [DataRow(RealtimeFrameType.OutputAudio)]
    [DataRow(RealtimeFrameType.PlaybackAudio)]
    public void EncodeOutputAudio_ThenParse_RoundtripsIdsAndPcm(byte type)
    {
        var pcm = BuildPcm(RealtimeFrameType.OutputPcmBytes);
        var frameBytes = RealtimeFrameCodec.EncodeOutputAudio(type, SessionId, "resp-1", "turn-2", 7, pcm);

        Assert.AreEqual(RealtimeFrameParseResult.Success,
            RealtimeFrameCodec.TryReadHeader(frameBytes, out var readType, out var length, out _));
        Assert.AreEqual(type, readType);
        Assert.AreEqual(48 + 6 + 6 + 960, length);

        var result = RealtimeFrameCodec.TryParseAudioFrame(
            readType, frameBytes.AsSpan(RealtimeFrameType.HeaderLength), out var frame, out var error);
        Assert.AreEqual(RealtimeFrameParseResult.Success, result);
        Assert.IsNull(error);
        Assert.AreEqual(SessionId, frame.SessionId);
        Assert.AreEqual("resp-1", frame.ResponseId);
        Assert.AreEqual("turn-2", frame.TurnId);
        Assert.AreEqual(7L, frame.ChunkId);
        Assert.AreEqual(48 + 6 + 6, frame.PcmOffset);
        Assert.AreEqual(960, frame.PcmLength);
        CollectionAssert.AreEqual(pcm,
            frameBytes[(RealtimeFrameType.HeaderLength + frame.PcmOffset)..][..frame.PcmLength]);
    }

    [TestMethod]
    public void EncodeOutputAudio_RejectsNonOutputType()
    {
        Assert.ThrowsExactly<ArgumentException>(() => RealtimeFrameCodec.EncodeOutputAudio(
            RealtimeFrameType.InputAudio, SessionId, "r", "t", -1, new byte[960]));
    }

    // ---------- 通用头校验与未知类型拒绝 ----------
    [TestMethod]
    public void TryParseAudioFrame_RejectsPayloadShorterThanFixedHeader()
    {
        AssertProtocolError(RealtimeFrameType.InputAudio, new byte[47]);
    }

    [TestMethod]
    public void TryParseAudioFrame_RejectsInvalidSessionId()
    {
        // 大写十六进制不符合 05 §2 的「32 位小写」要求。
        var payload = BuildAudioPayload(0, 0, -1, 48 + 640);
        payload[0] = (byte)'A';
        AssertProtocolError(RealtimeFrameType.InputAudio, payload);
    }

    [TestMethod]
    public void TryParseAudioFrame_RejectsNonVisibleAsciiId()
    {
        // 空格（0x20）不在可见字符区间 0x21..0x7E。
        var payload = BuildAudioPayload(1, 1, 0, 48 + 2 + 960);
        payload[48] = 0x20;
        AssertProtocolError(RealtimeFrameType.OutputAudio, payload);
    }

    [TestMethod]
    [DataRow(RealtimeFrameType.SessionOpen)]
    [DataRow(RealtimeFrameType.Ping)]
    [DataRow((byte)0xFF)]
    public void TryParseAudioFrame_RejectsNonAudioType(byte type)
    {
        // 非音频帧（含未知类型）不得进入音频解析路径。
        var payload = BuildAudioPayload(0, 0, -1, 48 + 640);
        AssertProtocolError(type, payload);
    }

    [TestMethod]
    public void IsKnown_RejectsUnknownTypes_AcceptsProtocolTypes()
    {
        // 未知类型由读循环按 05 §3 跳过载荷并计数，这里验证判定本身。
        Assert.IsFalse(RealtimeFrameType.IsKnown(0x00));
        Assert.IsFalse(RealtimeFrameType.IsKnown(0x19));
        Assert.IsFalse(RealtimeFrameType.IsKnown(0x9A));
        Assert.IsFalse(RealtimeFrameType.IsKnown(0xFF));
        Assert.IsTrue(RealtimeFrameType.IsKnown(RealtimeFrameType.SessionOpen));
        Assert.IsTrue(RealtimeFrameType.IsKnown(RealtimeFrameType.OutputAudio));
        Assert.IsFalse(RealtimeFrameType.IsAudioFrame(RealtimeFrameType.Caption));
    }

    // ---------- 辅助 ----------
    /// <summary>手工构造 5 字节帧头，长度字段可任意（含超限值），不分配载荷。</summary>
    private static byte[] BuildHeader(byte type, uint payloadLength)
    {
        var header = new byte[RealtimeFrameType.HeaderLength];
        header[0] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(1), payloadLength);
        return header;
    }

    /// <summary>
    /// 按 05 §4 布局构造音频载荷：48 字节固定头 + 填充区。声明长度与实际总长可独立指定，
    /// 用于制造「长度字段与载荷不符」的违例；填充区用可见 ASCII，避免误触其他校验。
    /// </summary>
    private static byte[] BuildAudioPayload(uint responseIdLength, uint turnIdLength, long chunkId, int totalLength)
    {
        var payload = new byte[totalLength];
        Encoding.ASCII.GetBytes(SessionId, payload.AsSpan(0, RealtimeFrameType.SessionIdLength));
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(32), responseIdLength);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(36), turnIdLength);
        BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(40), chunkId);
        payload.AsSpan(RealtimeFrameType.AudioHeaderLength).Fill((byte)'a');
        return payload;
    }

    /// <summary>生成可核对内容的 PCM 字节序列。</summary>
    private static byte[] BuildPcm(int length)
    {
        var pcm = new byte[length];
        for (var i = 0; i < length; i++)
        {
            pcm[i] = (byte)(i % 251);
        }
        return pcm;
    }

    private static void AssertProtocolError(byte type, byte[] payload)
    {
        var result = RealtimeFrameCodec.TryParseAudioFrame(type, payload, out var frame, out var error);
        Assert.AreEqual(RealtimeFrameParseResult.ProtocolError, result);
        Assert.IsNotNull(error);
        Assert.AreEqual(default, frame);
    }

    private static void AssertParseOutcome(byte type, byte[] payload, bool shouldSucceed)
    {
        var result = RealtimeFrameCodec.TryParseAudioFrame(type, payload, out _, out var error);
        if (shouldSucceed)
        {
            Assert.AreEqual(RealtimeFrameParseResult.Success, result);
            Assert.IsNull(error);
        }
        else
        {
            Assert.AreEqual(RealtimeFrameParseResult.ProtocolError, result);
            Assert.IsNotNull(error);
        }
    }
}