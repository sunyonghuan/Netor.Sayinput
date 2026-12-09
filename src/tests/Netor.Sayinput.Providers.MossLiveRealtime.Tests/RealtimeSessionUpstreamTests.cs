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
}