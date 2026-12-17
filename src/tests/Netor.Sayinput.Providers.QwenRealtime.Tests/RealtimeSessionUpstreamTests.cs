using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Netor.Sayinput.Providers.QwenRealtime.Tests;

/// <summary>qwen-realtime 假上游联调分册（7a-3）：本地 WebSocket 假上游验证建连握手、建连失败与音频转发，不连真实服务。</summary>
public sealed partial class RealtimeSessionFrameTests
{
    /// <summary>写入指向假上游端点的临时配置，返回配置文件路径。</summary>
    private static string WriteConfig(string endpoint)
    {
        var path = Path.GetTempFileName();
        File.WriteAllText(path, "{\"endpoint\":\"" + endpoint + "\",\"apiKey\":\"test-key\",\"model\":\"test-model\"}");
        return path;
    }

    /// <summary>删除临时配置文件，忽略删除异常。</summary>
    private static void DeleteConfig(string path)
    {
        try { File.Delete(path); } catch { }
    }

    /// <summary>解析 JSON 文本并取 type 字段值。</summary>
    private static string GetTypeOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("type").GetString()!;
    }

    /// <summary>与假上游完成会话建立握手：读掉状态帧、发 session.open、应答 created/updated，并断言 ready 帧。</summary>
    private static async Task HandshakeAsync(ServeProbe probe, FakeUpstreamServer server, CancellationToken ct)
    {
        // 读掉 warming/ready 两帧 ProcessState
        await probe.ReadFrameAsync(ct);
        await probe.ReadFrameAsync(ct);

        await probe.WriteFrameAsync(FrameSessionOpen, SessionOpenJson(SessionId));
        await server.SendTextAsync("{\"type\":\"session.created\",\"session\":{\"id\":\"up-sess-1\"}}", ct);

        var update = await server.ReceiveTextAsync(ct);
        Assert.AreEqual("session.update", GetTypeOf(update));
        await server.SendTextAsync("{\"type\":\"session.updated\",\"session\":{}}", ct);

        var (t, p) = await probe.ReadFrameAsync(ct);
        Assert.AreEqual(FrameReady, t);
        using var ready = JsonDocument.Parse(p);
        Assert.AreEqual(SessionId, ready.RootElement.GetProperty("sessionId").GetString());
    }

    /// <summary>用例1：与假上游建连成功，完成握手并返回 ready 帧。</summary>
    [TestMethod]
    public async Task SessionOpen_WithUpstream_ConnectsAndReturnsReady()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = await FakeUpstreamServer.StartAsync(cts.Token);
        var config = WriteConfig(server.Endpoint);
        try
        {
            using var probe = new ServeProbe(config);
            await HandshakeAsync(probe, server, cts.Token);
        }
        finally
        {
            DeleteConfig(config);
        }
    }

    /// <summary>用例2：假上游接受连接后立即断开，应先返回 failed（code=2001、recoverable=true），再返回 closed（reason=failed）。</summary>
    [TestMethod]
    public async Task SessionOpen_UpstreamClosed_ReturnsFailed2001ThenClosed()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = await FakeUpstreamServer.StartAsync(cts.Token);
        var config = WriteConfig(server.Endpoint);
        try
        {
            using var probe = new ServeProbe(config);
            // 读掉 warming/ready 两帧 ProcessState
            await probe.ReadFrameAsync(cts.Token);
            await probe.ReadFrameAsync(cts.Token);

            await probe.WriteFrameAsync(FrameSessionOpen, SessionOpenJson(SessionId));
            await server.AcceptAsync(cts.Token);
            await server.CloseAsync();

            var (ft, fp) = await probe.ReadFrameAsync(cts.Token);
            Assert.AreEqual(FrameFailed, ft);
            using (var failed = JsonDocument.Parse(fp))
            {
                Assert.AreEqual(2001, failed.RootElement.GetProperty("code").GetInt32());
                Assert.IsTrue(failed.RootElement.GetProperty("recoverable").GetBoolean());
            }

            var (ct2, cp) = await probe.ReadFrameAsync(cts.Token);
            Assert.AreEqual(FrameClosed, ct2);
            using var closed = JsonDocument.Parse(cp);
            Assert.AreEqual("failed", closed.RootElement.GetProperty("reason").GetString());
        }
        finally
        {
            DeleteConfig(config);
        }
    }

    /// <summary>用例3：握手后 5 个 20 ms 输入帧应按序合成一条 100 ms 的 Base64 input_audio_buffer.append；关闭会话后返回 closed（reason=completed、inputDropped=0）。</summary>
    [TestMethod]
    public async Task InputAudio_ForwardsBase64ToUpstream()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = await FakeUpstreamServer.StartAsync(cts.Token);
        var config = WriteConfig(server.Endpoint);
        try
        {
            using var probe = new ServeProbe(config);
            await HandshakeAsync(probe, server, cts.Token);

            const int frameBytes = 640;
            var expected = new byte[3200];
            for (int i = 0; i < expected.Length; i++)
            {
                expected[i] = (byte)((i + 1) % 251);
            }

            for (int offset = 0; offset < expected.Length; offset += frameBytes)
            {
                var frame = InputAudioFrame(SessionId);
                expected.AsSpan(offset, frameBytes).CopyTo(frame.AsSpan(frame.Length - frameBytes));
                await probe.WriteFrameAsync(FrameInputAudio, frame);
            }

            var audioJson = await server.ReceiveTextAsync(cts.Token);
            using (var doc = JsonDocument.Parse(audioJson))
            {
                Assert.AreEqual("input_audio_buffer.append", doc.RootElement.GetProperty("type").GetString());
                var pcm = Convert.FromBase64String(doc.RootElement.GetProperty("audio").GetString()!);
                Assert.AreEqual(3200, pcm.Length);
                CollectionAssert.AreEqual(expected, pcm);
            }

            await probe.WriteFrameAsync(FrameSessionClose, Encoding.UTF8.GetBytes("{\"sessionId\":\"" + SessionId + "\",\"reason\":\"stopped\"}"));
            // 唯一的 append 之后应直接收到 WebSocket Close，而非第二条文本消息。
            await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => server.ReceiveTextAsync(cts.Token));
            var (t, p) = await probe.ReadFrameAsync(cts.Token);
            Assert.AreEqual(FrameClosed, t);
            using var closed = JsonDocument.Parse(p);
            Assert.AreEqual("completed", closed.RootElement.GetProperty("reason").GetString());
            Assert.AreEqual(0, closed.RootElement.GetProperty("inputDropped").GetInt32());
        }
        finally
        {
            DeleteConfig(config);
        }
    }
    /// <summary>上行 InterruptOutput（05 §4）。</summary>
    private const byte FrameInterruptOutput = 0x14;

    /// <summary>下行 OutputInterrupted（05 §4）。</summary>
    private const byte FrameOutputInterrupted = 0x94;

    /// <summary>
    /// 用例 4（F-3）：0x14 InterruptOutput 只撤销目标输出，不得清空上行合块缓冲。
    /// 先送 3 帧（1920 B）留在合块缓冲，打断后再送 2 帧凑满 3200 B，
    /// 上游应收到一条 input_audio_buffer.append，其 PCM 恰为 3200 B 且顺序为打断前 3 帧 + 打断后 2 帧。
    /// </summary>
    [TestMethod]
    public async Task InterruptOutput_DoesNotClearUplinkBuffer()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = await FakeUpstreamServer.StartAsync(cts.Token);
        var config = WriteConfig(server.Endpoint);
        try
        {
            using var probe = new ServeProbe(config);
            await HandshakeAsync(probe, server, cts.Token);

            var frames = BuildInputAudioFrames(SessionId, 5);
            for (int i = 0; i < 3; i++)
            {
                await probe.WriteFrameAsync(FrameInputAudio, frames[i]);
            }

            var interruptJson = "{\"sessionId\":\"" + SessionId + "\",\"responseId\":\"r00000001\"}";
            await probe.WriteFrameAsync(FrameInterruptOutput, Encoding.UTF8.GetBytes(interruptJson));

            var (interruptedType, _) = await probe.ReadFrameAsync(cts.Token);
            Assert.AreEqual(FrameOutputInterrupted, interruptedType, "打断应先回 0x94 OutputInterrupted");

            for (int i = 3; i < 5; i++)
            {
                await probe.WriteFrameAsync(FrameInputAudio, frames[i]);
            }

            string? audioJson = null;
            for (int attempt = 0; attempt < 4 && audioJson is null; attempt++)
            {
                var message = await server.ReceiveTextAsync(cts.Token);
                if (GetTypeOf(message) == "input_audio_buffer.append")
                {
                    audioJson = message;
                }
            }

            Assert.IsNotNull(audioJson, "打断后累计满 3200 B 应产生一条 input_audio_buffer.append");
            using (var doc = JsonDocument.Parse(audioJson))
            {
                var pcm = Convert.FromBase64String(doc.RootElement.GetProperty("audio").GetString()!);
                Assert.AreEqual(3200, pcm.Length, "打断不清上行缓冲：残余 1920 B 应随下一满块整体上送");

                var expected = new byte[3200];
                for (int i = 0; i < 5; i++)
                {
                    frames[i].AsSpan(frames[i].Length - 640, 640).CopyTo(expected.AsSpan(i * 640));
                }

                CollectionAssert.AreEqual(expected, pcm, "上送内容应保持到达顺序，不丢打断前的 1920 B");
            }
        }
        finally
        {
            DeleteConfig(config);
        }
    }

    /// <summary>构造 count 个 0x11 InputAudio 帧：48 字节头 + 640 字节 PCM，PCM 逐帧填不同字节便于校验顺序。</summary>
    private static byte[][] BuildInputAudioFrames(string sessionId, int count)
    {
        var frames = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            var frame = InputAudioFrame(sessionId);
            frame.AsSpan(frame.Length - 640, 640).Fill((byte)(0xA0 + i));
            frames[i] = frame;
        }

        return frames;
    }
}