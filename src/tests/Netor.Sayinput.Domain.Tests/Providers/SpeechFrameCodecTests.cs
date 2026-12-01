using System.Buffers.Binary;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Domain.Tests.Providers;

/// <summary>
/// 帧编解码往返与边界（03 §3、02 §13 C-14 / TC-PRV-06）。
/// 覆盖截断帧、超长帧拒收、未知帧跳过、方向位判定与固定常量。
/// </summary>
[TestClass]
public sealed class SpeechFrameCodecTests
{
    [TestMethod]
    public void 空载荷帧往返()
    {
        var frame = SpeechFrameCodec.EncodeEmpty(SpeechFrameType.Ping);

        Assert.AreEqual(SpeechFrameType.HeaderLength, frame.Length);
        Assert.AreEqual(SpeechFrameType.Ping, frame[0]);
        Assert.AreEqual(0u, BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(1)));

        Assert.IsTrue(SpeechFrameCodec.TryReadHeader(frame, out var type, out var length));
        Assert.AreEqual(SpeechFrameType.Ping, type);
        Assert.AreEqual(0, length);
    }

    [TestMethod]
    public void 音频帧往返且长度等于固定值()
    {
        var payload = new byte[SpeechFrameType.AudioChunkBytes];
        Random.Shared.NextBytes(payload);

        var frame = SpeechFrameCodec.Encode(SpeechFrameType.AudioChunk, payload);

        Assert.AreEqual(SpeechFrameType.HeaderLength + SpeechFrameType.AudioChunkBytes, frame.Length);
        Assert.IsTrue(SpeechFrameCodec.TryReadHeader(frame, out var type, out var length));
        Assert.AreEqual(SpeechFrameType.AudioChunk, type);
        Assert.AreEqual(SpeechFrameType.AudioChunkBytes, length);

        var body = frame.AsSpan(SpeechFrameType.HeaderLength);
        CollectionAssert.AreEqual(payload, body.ToArray());
    }

    [TestMethod]
    public void 头不完整时应返回false()
    {
        var buffer = new byte[4];

        Assert.IsFalse(SpeechFrameCodec.TryReadHeader(buffer, out _, out _));
    }

    [TestMethod]
    public void 超限载荷应拒绝且不分配()
    {
        var header = new byte[SpeechFrameType.HeaderLength];
        header[0] = SpeechFrameType.AudioChunk;
        BinaryPrimitives.WriteUInt32LittleEndian(
            header.AsSpan(1),
            (uint)(SpeechFrameType.MaxFrameLength + 1));

        Assert.ThrowsExactly<SpeechProtocolException>(() =>
            SpeechFrameCodec.TryReadHeader(header, out _, out _));
    }

    [TestMethod]
    public void 写入超限载荷应拒绝()
    {
        var payload = new byte[SpeechFrameType.MaxFrameLength + 1];
        var destination = new byte[SpeechFrameType.HeaderLength + payload.Length];

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            SpeechFrameCodec.WriteFrame(destination, SpeechFrameType.AudioChunk, payload));
    }

    [TestMethod]
    public void 目标缓冲不足应拒绝()
    {
        var payload = new byte[16];
        var destination = new byte[SpeechFrameType.HeaderLength + 8];

        Assert.ThrowsExactly<ArgumentException>(() =>
            SpeechFrameCodec.WriteFrame(destination, SpeechFrameType.AudioChunk, payload));
    }

    [TestMethod]
    public void 方向位判定()
    {
        Assert.IsTrue(SpeechFrameType.IsUplink(SpeechFrameType.SessionStart));
        Assert.IsTrue(SpeechFrameType.IsUplink(SpeechFrameType.Ping));
        Assert.IsFalse(SpeechFrameType.IsUplink(SpeechFrameType.Partial));

        Assert.IsTrue(SpeechFrameType.IsDownlink(SpeechFrameType.ProcessState));
        Assert.IsTrue(SpeechFrameType.IsDownlink(SpeechFrameType.Pong));
        Assert.IsFalse(SpeechFrameType.IsDownlink(SpeechFrameType.AudioChunk));
    }

    [TestMethod]
    public void 未知帧类型不被误判为已知()
    {
        Assert.IsFalse(SpeechFrameType.IsKnown(0x7F));
        Assert.IsFalse(SpeechFrameType.IsKnown(0x90));
        Assert.IsTrue(SpeechFrameType.IsKnown(SpeechFrameType.Closed));
    }

    [TestMethod]
    public void 固定常量与契约一致()
    {
        // 从常量取到局部变量再断言，避免 analyzer 把字面量比对报成恒真。
        var protocolVersion = SpeechFrameType.ProtocolVersion;
        var headerLength = SpeechFrameType.HeaderLength;
        var maxFrameLength = SpeechFrameType.MaxFrameLength;
        var chunkBytes = SpeechFrameType.AudioChunkBytes;
        var maxUnknown = SpeechFrameType.MaxConsecutiveUnknownFrames;

        Assert.AreEqual(2, protocolVersion, "03 头部表：协议版本 2");
        Assert.AreEqual(5, headerLength, "1 字节类型 + 4 字节长度");
        Assert.AreEqual(1024 * 1024, maxFrameLength, "MaxFrameLength = 1 MiB");
        Assert.AreEqual(1280, chunkBytes, "16000 × 40 / 1000 × 2");
        Assert.AreEqual(100, maxUnknown);
    }


    [TestMethod]
    public void 主进程音频声明与契约一致()
    {
        var audio = SessionAudioDescriptor.MainProcess;

        Assert.AreEqual(16000, audio.SampleRate);
        Assert.AreEqual(1, audio.Channels);
        Assert.AreEqual("pcm_s16le", audio.Format);
        Assert.AreEqual(40, audio.ChunkMs);
        Assert.IsTrue(audio.IsSupported);
    }

    [TestMethod]
    public void 非契约音频参数应判为不支持()
    {
        var audio = new SessionAudioDescriptor { SampleRate = 8000 };

        Assert.IsFalse(audio.IsSupported);
    }

    [TestMethod]
    public void 错误码可恢复性()
    {
        Assert.IsTrue(SpeechErrorCode.IsRecoverable(SpeechErrorCode.ProviderConnectFailed));
        Assert.IsTrue(SpeechErrorCode.IsRecoverable(SpeechErrorCode.UpstreamClosed));
        Assert.IsFalse(SpeechErrorCode.IsRecoverable(SpeechErrorCode.ProviderAuthFailed));
        Assert.IsFalse(SpeechErrorCode.IsRecoverable(SpeechErrorCode.ProtocolVersionMismatch));
    }
}
