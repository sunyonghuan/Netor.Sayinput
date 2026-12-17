using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

/// <summary>moss-live-realtime 假上游联调分册（8a-3）：本地 WebSocket 假上游验证 attach 握手、建连失败与二进制音频转发，不连真实服务。</summary>
public sealed partial class RealtimeSessionFrameTests
{
    /// <summary>写入指向假上游端点的临时配置文件，返回文件路径。</summary>
    private static string WriteConfig(string endpoint)
    {
        var path = Path.GetTempFileName();
        File.WriteAllText(path, $"{{\"endpoint\":\"{endpoint}\",\"apiKey\":\"test-key\",\"model\":\"test-model\"}}");
        return path;
    }

    /// <summary>删除临时配置文件，忽略删除过程中的任何异常。</summary>
    private static void DeleteConfig(string path)
    {
        try { File.Delete(path); } catch { }
    }

    /// <summary>解析 JSON 消息并取出 action 字段（MOSS 实时接口上下行事件动词键均为 action）。</summary>
    private static string? GetTypeOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("action").GetString();
    }

    /// <summary>完成标准握手：读掉 warming/ready 两帧，发 SessionOpen，依次经过 attach_session、session.update、mic_state，最终断言 Ready 帧。</summary>
    private static async Task HandshakeAsync(ServeProbe probe, FakeUpstreamServer server, CancellationToken ct)
    {
        await probe.ReadFrameAsync(ct); // warming
        await probe.ReadFrameAsync(ct); // ready

        await probe.WriteFrameAsync(FrameSessionOpen, SessionOpenJson(SessionId));

        var attach = await server.ReceiveTextAsync(ct);
        Assert.AreEqual("attach_session", GetTypeOf(attach));
        await server.SendTextAsync("{\"action\":\"session_attached\",\"data\":{\"session_id\":\"up-sess-1\"}}", ct);

        var update = await server.ReceiveTextAsync(ct);
        Assert.AreEqual("session.update", GetTypeOf(update));
        await server.SendTextAsync("{\"action\":\"session.updated\",\"data\":{}}", ct);

        var mic = await server.ReceiveTextAsync(ct);
        Assert.AreEqual("mic_state", GetTypeOf(mic));

        var (t, p) = await probe.ReadFrameAsync(ct);
        Assert.AreEqual(FrameReady, t);
        using var ready = JsonDocument.Parse(p);
        Assert.AreEqual(SessionId, ready.RootElement.GetProperty("sessionId").GetString());
    }

    /// <summary>用例 1：携带假上游配置的 SessionOpen 完成 attach 握手并返回 Ready。</summary>
    [TestMethod]
    public async Task SessionOpen_WithUpstream_AttachesAndReturnsReady()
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

    /// <summary>用例 2：上游建连后立即被关闭，应先返回 Failed(code=2001, recoverable=true)，再返回 Closed(reason=failed)。</summary>
    [TestMethod]
    public async Task SessionOpen_UpstreamClosed_ReturnsFailed2001ThenClosed()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = await FakeUpstreamServer.StartAsync(cts.Token);
        var config = WriteConfig(server.Endpoint);
        try
        {
            using var probe = new ServeProbe(config);
            await probe.ReadFrameAsync(cts.Token); // warming
            await probe.ReadFrameAsync(cts.Token); // ready
            await probe.WriteFrameAsync(FrameSessionOpen, SessionOpenJson(SessionId));

            await server.AcceptAsync(cts.Token);
            await server.CloseAsync();

            var (failedType, failedPayload) = await probe.ReadFrameAsync(cts.Token);
            Assert.AreEqual(FrameFailed, failedType);
            using (var failed = JsonDocument.Parse(failedPayload))
            {
                Assert.AreEqual(2001, failed.RootElement.GetProperty("code").GetInt32());
                Assert.IsTrue(failed.RootElement.GetProperty("recoverable").GetBoolean());
            }

            var (closedType, closedPayload) = await probe.ReadFrameAsync(cts.Token);
            Assert.AreEqual(FrameClosed, closedType);
            using var closed = JsonDocument.Parse(closedPayload);
            Assert.AreEqual("failed", closed.RootElement.GetProperty("reason").GetString());
        }
        finally
        {
            DeleteConfig(config);
        }
    }

    /// <summary>用例 3：握手后发送 SessionClose(stopped)，上游收到 session.close 并回 session.closed，本地返回 Closed(reason=completed, inputDropped=0)。</summary>
    [TestMethod]
    public async Task SessionClose_ClosesUpstreamWithCompleted()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = await FakeUpstreamServer.StartAsync(cts.Token);
        var config = WriteConfig(server.Endpoint);
        try
        {
            using var probe = new ServeProbe(config);
            await HandshakeAsync(probe, server, cts.Token);

            var closeJson = $"{{\"sessionId\":\"{SessionId}\",\"reason\":\"stopped\"}}";
            await probe.WriteFrameAsync(FrameSessionClose, Encoding.UTF8.GetBytes(closeJson));

            var closeMsg = await server.ReceiveTextAsync(cts.Token);
            Assert.AreEqual("session.close", GetTypeOf(closeMsg));
            await server.SendTextAsync("{\"action\":\"session.closed\",\"data\":{\"session_id\":\"up-sess-1\"}}", cts.Token);

            var (t, p) = await probe.ReadFrameAsync(cts.Token);
            Assert.AreEqual(FrameClosed, t);
            using var doc = JsonDocument.Parse(p);
            Assert.AreEqual("completed", doc.RootElement.GetProperty("reason").GetString());
            Assert.AreEqual(0, doc.RootElement.GetProperty("inputDropped").GetInt32());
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
    /// 上游应收到一整块 3200 B，内容按到达顺序为打断前 3 帧 + 打断后 2 帧。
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

            byte[][] frames = BuildInputAudioFrames(SessionId, 5);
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

            var chunk = await ReceiveBinaryAsync(server, cts.Token);
            Assert.AreEqual(3200, chunk.Length, "打断不清上行缓冲：残余 1920 B 应随下一满块整块上送");

            var expected = new byte[3200];
            for (int i = 0; i < 5; i++)
            {
                frames[i].AsSpan(frames[i].Length - 640, 640).CopyTo(expected.AsSpan(i * 640));
            }

            CollectionAssert.AreEqual(expected, chunk, "上送内容应保持到达顺序，不丢打断前的 1920 B");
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

    /// <summary>从服务端 socket 读一条完整二进制消息（跳过其间的文本消息）。</summary>
    private static async Task<byte[]> ReceiveBinaryAsync(FakeUpstreamServer server, CancellationToken ct)
    {
        var socket = await server.AcceptAsync(ct);
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
            {
                throw new EndOfStreamException("上游连接已关闭。");
            }

            if (result.Count > 0)
            {
                message.Write(buffer, 0, result.Count);
            }

            if (!result.EndOfMessage)
            {
                continue;
            }

            if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Binary)
            {
                return message.ToArray();
            }

            message.SetLength(0);
        }
    }
}