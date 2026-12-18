using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.QwenRealtime.Tests;

public sealed partial class RealtimeSessionFrameTests
{
    // F-2：每帧 640 B，成功送达的 3200 B 整块不计丢弃。
    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(2, 2)]
    [DataRow(3, 3)]
    [DataRow(4, 4)]
    [DataRow(5, 0)]
    [DataRow(6, 1)]
    [DataRow(7, 2)]
    [DataRow(8, 3)]
    [DataRow(9, 4)]
    public Task SessionClose_InputDroppedCountsResidualFrames(int frames, int expected) =>
        AssertResidualFramesAsync(frames, expected, disconnect: false);

    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(2, 2)]
    [DataRow(3, 3)]
    [DataRow(4, 4)]
    [DataRow(5, 0)]
    [DataRow(6, 1)]
    [DataRow(7, 2)]
    [DataRow(8, 3)]
    [DataRow(9, 4)]
    public Task UpstreamDisconnect_InputDroppedCountsResidualFrames(int frames, int expected) =>
        AssertResidualFramesAsync(frames, expected, disconnect: true);

    private static async Task AssertResidualFramesAsync(int frames, int expected, bool disconnect)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = cts.Token;
        await using var server = await FakeUpstreamServer.StartAsync(ct);
        var config = WriteConfig(server.Endpoint);
        try
        {
            using var probe = new ServeProbe(config);
            await HandshakeAsync(probe, server, ct);
            foreach (var frame in BuildInputAudioFrames(SessionId, frames))
            {
                await probe.WriteFrameAsync(FrameInputAudio, frame);
            }

            if (frames >= 5)
            {
                var append = await server.ReceiveTextAsync(ct);
                Assert.AreEqual("input_audio_buffer.append", GetTypeOf(append));
                using var doc = JsonDocument.Parse(append);
                Assert.AreEqual(3200, doc.RootElement.GetProperty("audio").GetBytesFromBase64().Length);
            }

            if (disconnect)
            {
                // 用同一输入流的 Pong 确认此前的音频帧已处理，再断开上游。
                await probe.WriteFrameAsync(FramePing, []);
                Assert.AreEqual(FramePong, (await probe.ReadFrameAsync(ct)).Type);
                await server.CloseAsync();
                Assert.AreEqual(FrameFailed, (await probe.ReadFrameAsync(ct)).Type);
            }
            else
            {
                var closeJson = $"{{\"sessionId\":\"{SessionId}\",\"reason\":\"stopped\"}}";
                await probe.WriteFrameAsync(FrameSessionClose, Encoding.UTF8.GetBytes(closeJson));
                await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => server.ReceiveTextAsync(ct));
            }

            var (type, payload) = await probe.ReadFrameAsync(ct);
            Assert.AreEqual(FrameClosed, type);
            using var closed = JsonDocument.Parse(payload);
            var root = closed.RootElement;
            Assert.AreEqual(SessionId, root.GetProperty("sessionId").GetString());
            Assert.AreEqual(disconnect ? "failed" : "completed", root.GetProperty("reason").GetString());
            Assert.AreEqual(expected, root.GetProperty("inputDropped").GetInt32(),
                $"Closed.inputDropped：输入 {frames} 帧，每帧 640 B");
        }
        finally
        {
            DeleteConfig(config);
        }
    }
}
