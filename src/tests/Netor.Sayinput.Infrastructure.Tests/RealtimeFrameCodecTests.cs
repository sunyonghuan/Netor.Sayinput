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

    // ---------- 帧类型常量（05 §4 帧类型表；0x92/0x16/0x17 已废弃但类型号保留不复用） ----------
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
        CollectionAssert.AreEqual(expectedUplink, actualUplink, "上行帧类型字节值必须与 05 §4 帧类型表一致（含废弃保留号）");

        byte[] actualDownlink =
        [
            RealtimeFrameType.ProcessState, RealtimeFrameType.Ready, RealtimeFrameType.OutputAudio,
            RealtimeFrameType.Caption, RealtimeFrameType.OutputInterrupted, RealtimeFrameType.ResponseDone,
            RealtimeFrameType.ToolCall, RealtimeFrameType.Failed, RealtimeFrameType.Closed, RealtimeFrameType.Pong,
        ];
        byte[] expectedDownlink = [0x90, 0x91, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99];
        CollectionAssert.AreEqual(expectedDownlink, actualDownlink, "下行帧类型字节值必须与 05 §4 帧类型表一致（含废弃保留号）");

        // OutputPcmBytes 已随下行 PCM 退出 IPC 删除（2026-12-08 修订），不再断言。
        int[] actualConstants =
        [
            RealtimeFrameType.ProtocolVersion, RealtimeFrameType.HeaderLength, RealtimeFrameType.MaxFrameLength,
            RealtimeFrameType.AudioHeaderLength, RealtimeFrameType.SessionIdLength, RealtimeFrameType.MaxIdBytes,
            RealtimeFrameType.InputPcmBytes,
        ];
        int[] expectedConstants = [1, 5, 1024 * 1024, 48, 32, 128, 640];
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
        // 已废弃的 0x92/0x16/0x17 归入未知侧（2026-12-08 修订，类型号保留但不再已知）。
        Assert.IsFalse(RealtimeFrameType.IsKnown(RealtimeFrameType.OutputAudio));
        Assert.IsFalse(RealtimeFrameType.IsKnown(RealtimeFrameType.PlaybackAck));
        Assert.IsFalse(RealtimeFrameType.IsKnown(RealtimeFrameType.PlaybackAudio));
        Assert.IsTrue(RealtimeFrameType.IsKnown(RealtimeFrameType.SessionOpen));
        Assert.IsTrue(RealtimeFrameType.IsKnown(RealtimeFrameType.InputAudio));
        Assert.IsFalse(RealtimeFrameType.IsAudioFrame(RealtimeFrameType.Caption));
    }

    [TestMethod]
    public void DeprecatedTypes_TreatedAsUnknown()
    {
        // 2026-12-08 修订：播放归属移交 Provider、下行 PCM 退出 IPC，
        // 0x92/0x16/0x17 既不是已知类型，也不再进入音频解析路径。
        byte[] deprecatedTypes =
        [
            RealtimeFrameType.OutputAudio, RealtimeFrameType.PlaybackAck, RealtimeFrameType.PlaybackAudio,
        ];
        foreach (var type in deprecatedTypes)
        {
            Assert.IsFalse(RealtimeFrameType.IsKnown(type));
            Assert.IsFalse(RealtimeFrameType.IsAudioFrame(type));
        }
    }

    /// <summary>
    /// 2026-12-08 播放归属修订：废弃帧 0x92/0x16/0x17 在帧头层仍可解析（供读循环跳载荷），
    /// TryReadHeader 返回 Success、payloadLength 原样给出、error 为 null——锁定「帧头可解析、跳帧交读循环」分层契约。
    /// </summary>
    [TestMethod]
    public void TryReadHeader_DeprecatedType_ParsesHeaderForSkipping()
    {
        byte[] deprecatedTypes =
        [
            RealtimeFrameType.OutputAudio, RealtimeFrameType.PlaybackAck, RealtimeFrameType.PlaybackAudio,
        ];
        int[] lengths = [0, 640];
        foreach (var type in deprecatedTypes)
        {
            foreach (var length in lengths)
            {
                var header = BuildHeader(type, (uint)length);
                var result = RealtimeFrameCodec.TryReadHeader(header, out var readType, out var payloadLength, out var error);
                Assert.AreEqual(RealtimeFrameParseResult.Success, result);
                Assert.AreEqual(type, readType);
                Assert.AreEqual(length, payloadLength);
                Assert.IsNull(error);
            }
        }
    }

    /// <summary>
    /// 2026-12-08 播放归属修订：废弃号 0x92/0x16/0x17 不得进入音频解析，即使载荷符合 48+640 头布局，
    /// 也一律 ProtocolError、error 非空、frame 保持 default。
    /// </summary>
    [TestMethod]
    [DataRow(RealtimeFrameType.OutputAudio)]
    [DataRow(RealtimeFrameType.PlaybackAck)]
    [DataRow(RealtimeFrameType.PlaybackAudio)]
    public void TryParseAudioFrame_RejectsDeprecatedTypes(byte type)
    {
        var payload = BuildAudioPayload(0, 0, -1, 48 + 640);
        AssertProtocolError(type, payload);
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
}