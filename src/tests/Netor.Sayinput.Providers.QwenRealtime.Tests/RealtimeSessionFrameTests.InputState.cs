using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.QwenRealtime.Tests;

public sealed partial class RealtimeSessionFrameTests
{
    private const byte FrameInputState = 0x12;
    private const byte FrameCaption = 0x93;
    private const int InputFrameBytes = 640;
    private const string OtherSessionId = "fedcba9876543210fedcba9876543210";
    private static readonly TimeSpan InputTimeout = TimeSpan.FromSeconds(15);

    // 05 §2–4：每帧只有一处非法。保持 stdin 打开，确保是协议错误终止进程，不是正常 EOF。
    [TestMethod]
    [DataRow($$"""{"sessionId":"{{SessionId}}"}""")]
    [DataRow($$"""{"sessionId":"{{SessionId}}","enabled":"false"}""")]
    [DataRow("""{"sessionId":"0123456789abcdef0123456789abcdeF","enabled":false}""")]
    public async Task InputState_InvalidPayload_ExitsWithCode3WithoutReply(string json)
    {
        using var probe = new ServeProbe();
        using var timeout = new CancellationTokenSource(InputTimeout);
        var ct = timeout.Token;
        Assert.AreEqual(FrameProcessState, (await probe.ReadFrameAsync(ct).WaitAsync(ct)).Type);
        Assert.AreEqual(FrameProcessState, (await probe.ReadFrameAsync(ct).WaitAsync(ct)).Type);
        await probe.WriteFrameAsync(FrameSessionOpen, SessionOpenJson(SessionId));
        Assert.AreEqual(FrameReady, (await probe.ReadFrameAsync(ct).WaitAsync(ct)).Type);

        await probe.WriteFrameAsync(FrameInputState, Encoding.UTF8.GetBytes(json));
        await probe.Process.WaitForExitAsync(ct);
        Assert.AreEqual(3, probe.Process.ExitCode);
        Assert.AreEqual(-1, probe.Process.StandardOutput.BaseStream.ReadByte(), "协议错误后应直接 EOF，不能再发 Failed/Closed");
    }

    // 05 §4：同一组连续标记的 PCM，避免旧帧与新帧同值而漏检串块。
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task InputState_DisableAndResume_OnlyForwardsFiveFreshFrames(bool repeatState) =>
        WithInputSessionAsync(async (probe, socket, ct) =>
        {
            var frames = BuildInputAudioFrames(SessionId, 15);
            await WriteAudioAsync(probe, frames[..3]);
            await WriteInputStateAsync(probe, false);
            await WriteAudioAsync(probe, frames[3..5]);
            if (repeatState)
            {
                await WriteInputStateAsync(probe, false); // 不重计已清掉的 3 帧。
            }
            await WriteAudioAsync(probe, frames[5..10]);

            await WriteInputStateAsync(probe, true);
            await WriteAudioAsync(probe, frames[10..12]);
            if (repeatState)
            {
                await WriteInputStateAsync(probe, true); // 不清掉恢复后已攒的 2 帧。
            }
            await WriteAudioAsync(probe, frames[12..]);

            await AssertNextBlockAsync(socket, frames[10..], ct);
            await AssertInputCloseAsync(probe, socket, SessionId, 10, ct);
        });

    [TestMethod]
    public Task InputState_OtherSession_CannotResumeMuteOrMixAudio() =>
        WithInputSessionAsync(async (probe, socket, ct) =>
        {
            var frames = BuildInputAudioFrames(SessionId, 10);
            var foreign = InputAudioFrame(OtherSessionId);
            await WriteInputStateAsync(probe, false);
            await WriteInputStateAsync(probe, true, OtherSessionId);
            await probe.WriteFrameAsync(FrameInputAudio, foreign);
            await WriteAudioAsync(probe, frames[..5]);

            await WriteInputStateAsync(probe, true);
            await WriteAudioAsync(probe, frames[5..7]);
            await WriteInputStateAsync(probe, false, OtherSessionId);
            await probe.WriteFrameAsync(FrameInputAudio, foreign);
            await WriteAudioAsync(probe, frames[7..]);

            await AssertNextBlockAsync(socket, frames[5..], ct);
            await AssertInputCloseAsync(probe, socket, SessionId, 5, ct);
        });

    [TestMethod]
    public Task InputState_Disabled_CaptionAndExplicitCancelStillWorkWithoutResumingInput() =>
        WithInputSessionAsync(async (probe, socket, ct) =>
        {
            await WriteInputStateAsync(probe, false);
            // 两条独立通道：用 Pong 确认关输入已生效，之后才下发上游字幕。
            await probe.WriteFrameAsync(FramePing, []);
            Assert.AreEqual(FramePong, (await probe.ReadFrameAsync(ct).WaitAsync(ct)).Type);
            await SendTextAsync(socket,
                """{"type":"response.audio_transcript.delta","response_id":"resp1","item_id":"item1","content_index":0,"delta":"speaking"}""", ct);
            var caption = await probe.ReadFrameAsync(ct).WaitAsync(ct);
            Assert.AreEqual(FrameCaption, caption.Type);
            using var text = JsonDocument.Parse(caption.Payload);
            Assert.AreEqual(SessionId, text.RootElement.GetProperty("sessionId").GetString());
            Assert.AreEqual("speaking", text.RootElement.GetProperty("text").GetString());
            var responseId = text.RootElement.GetProperty("responseId").GetString();
            Assert.AreEqual("r00000001", responseId);

            var cancel = $$"""{"sessionId":"{{SessionId}}","responseId":"{{responseId}}"}""";
            await probe.WriteFrameAsync(FrameInterruptOutput, Encoding.UTF8.GetBytes(cancel));
            var interrupted = await probe.ReadFrameAsync(ct).WaitAsync(ct);
            Assert.AreEqual(FrameOutputInterrupted, interrupted.Type);
            using var ack = JsonDocument.Parse(interrupted.Payload);
            Assert.AreEqual(SessionId, ack.RootElement.GetProperty("sessionId").GetString());
            Assert.AreEqual(responseId, ack.RootElement.GetProperty("responseId").GetString());
            Assert.AreEqual("explicitCancel", ack.RootElement.GetProperty("reason").GetString());
            Assert.AreEqual("response.cancel", await ReadActionAsync(socket, ct));

            await WriteAudioAsync(probe, BuildInputAudioFrames(SessionId, 5));
            await AssertInputCloseAsync(probe, socket, SessionId, 5, ct);
        });

    [TestMethod]
    public async Task InputState_ReopenAfterMuted_StartsEnabledWithFreshCount()
    {
        // FakeUpstreamServer 只交付首条连接。重开需同一地址连续接受两次 WebSocket，不能换进程。
        using var timeout = new CancellationTokenSource(InputTimeout);
        var ct = timeout.Token;
        using var port = new TcpListener(IPAddress.Loopback, 0);
        port.Start();
        var address = $"127.0.0.1:{((IPEndPoint)port.LocalEndpoint).Port}/";
        port.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://{address}");
        listener.Start();
        var config = WriteConfig($"ws://{address}");
        try
        {
            using var probe = new ServeProbe(config);
            Assert.AreEqual(FrameProcessState, (await probe.ReadFrameAsync(ct).WaitAsync(ct)).Type);
            Assert.AreEqual(FrameProcessState, (await probe.ReadFrameAsync(ct).WaitAsync(ct)).Type);
            using var first = await OpenInputSocketAsync(probe, listener, SessionId, ct);
            await WriteAudioAsync(probe, BuildInputAudioFrames(SessionId, 3));
            await WriteInputStateAsync(probe, false);
            await AssertInputCloseAsync(probe, first, SessionId, 3, ct);

            using var second = await OpenInputSocketAsync(probe, listener, OtherSessionId, ct);
            var fresh = BuildInputAudioFrames(OtherSessionId, 8)[3..];
            await WriteAudioAsync(probe, fresh); // 不发 enabled=true。

            await AssertNextBlockAsync(second, fresh, ct);
            await AssertInputCloseAsync(probe, second, OtherSessionId, 0, ct);
        }
        finally
        {
            DeleteConfig(config);
        }
    }

    [TestMethod]
    public async Task InputLedger_RepeatedSwitches_DropResidualAndMutedFramesExactlyOnce()
    {
        var ledger = new RealtimeSession.InputLedger(SessionId);
        var frames = BuildInputAudioFrames(SessionId, 15);
        var sent = new List<byte[]>();
        Task Record(byte[] block)
        {
            sent.Add(block);
            return Task.CompletedTask;
        }

        void AppendWithoutSend(byte[][] batch)
        {
            foreach (var frame in batch)
            {
                Assert.IsNull(ledger.Append(frame.AsSpan(^InputFrameBytes), Record), "Unexpected block reservation");
            }
        }

        AppendWithoutSend(frames[..3]);
        ledger.SetInputEnabled(false);
        Assert.IsTrue(ledger.IsOpen);
        AppendWithoutSend(frames[3..5]);
        ledger.SetInputEnabled(false);
        AppendWithoutSend(frames[5..10]);
        ledger.SetInputEnabled(true);
        AppendWithoutSend(frames[10..12]);
        ledger.SetInputEnabled(true);
        AppendWithoutSend(frames[12..14]);
        var send = ledger.Append(frames[^1].AsSpan(^InputFrameBytes), Record);

        Assert.IsNotNull(send);
        await send.WaitAsync(InputTimeout);
        Assert.HasCount(1, sent);
        AssertInputBlock(frames[10..], sent[0]);
        Assert.AreEqual<long?>(10L, await ledger.TrySealAsync().WaitAsync(InputTimeout));
        Assert.IsNull(await ledger.TrySealAsync());
    }

    [TestMethod]
    [DataRow(false, 1L)]
    [DataRow(true, 6L)]
    public async Task InputLedger_DisableDuringSend_PreservesInFlightBlockAndCountsItsResult(bool fail, long expected)
    {
        var ledger = new RealtimeSession.InputLedger(SessionId);
        var frames = BuildInputAudioFrames(SessionId, 5);
        var started = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var network = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Send(byte[] block)
        {
            started.SetResult(block);
            return network.Task;
        }

        foreach (var frame in frames[..4])
        {
            Assert.IsNull(ledger.Append(frame.AsSpan(^InputFrameBytes), Send));
        }
        var send = ledger.Append(frames[^1].AsSpan(^InputFrameBytes), Send);
        Assert.IsNotNull(send);
        var inFlight = await started.Task.WaitAsync(InputTimeout);
        ledger.SetInputEnabled(false);
        Assert.IsNull(ledger.Append(frames[0].AsSpan(^InputFrameBytes), Send));
        ledger.SetInputEnabled(true);
        if (fail)
        {
            network.SetException(new IOException());
        }
        else
        {
            network.SetResult();
        }

        await send.WaitAsync(InputTimeout);
        AssertInputBlock(frames, inFlight);
        Assert.AreEqual<long?>(expected, await ledger.TrySealAsync().WaitAsync(InputTimeout));
    }

    private static async Task WithInputSessionAsync(Func<ServeProbe, WebSocket, CancellationToken, Task> scenario)
    {
        using var timeout = new CancellationTokenSource(InputTimeout);
        var ct = timeout.Token;
        await using var server = await FakeUpstreamServer.StartAsync(ct);
        var config = WriteConfig(server.Endpoint);
        try
        {
            using var probe = new ServeProbe(config);
            await HandshakeAsync(probe, server, ct).WaitAsync(ct);
            await scenario(probe, await server.AcceptAsync(ct), ct).WaitAsync(ct);
        }
        finally
        {
            DeleteConfig(config);
        }
    }

    private static Task WriteInputStateAsync(ServeProbe probe, bool enabled, string sessionId = SessionId)
    {
        var value = enabled ? "true" : "false";
        var state = $$"""{"sessionId":"{{sessionId}}","enabled":{{value}}}""";
        return probe.WriteFrameAsync(FrameInputState, Encoding.UTF8.GetBytes(state));
    }

    private static async Task WriteAudioAsync(ServeProbe probe, byte[][] frames)
    {
        foreach (var frame in frames)
        {
            await probe.WriteFrameAsync(FrameInputAudio, frame);
        }
    }

    private static void AssertInputBlock(byte[][] frames, byte[] actual)
    {
        var expected = frames.SelectMany(frame => frame[^InputFrameBytes..]).ToArray();
        Assert.HasCount(3200, actual, "Expected one 100 ms PCM block");
        CollectionAssert.AreEqual(expected, actual, "Unexpected PCM content or frame order");
    }

    private static async Task AssertNextBlockAsync(WebSocket socket, byte[][] frames, CancellationToken ct)
    {
        using var append = JsonDocument.Parse(await ReadUpstreamAsync(socket, WebSocketMessageType.Text, ct));
        Assert.AreEqual("input_audio_buffer.append", append.RootElement.GetProperty("type").GetString());
        AssertInputBlock(frames, append.RootElement.GetProperty("audio").GetBytesFromBase64());
    }

    private static async Task AssertInputCloseAsync(
        ServeProbe probe, WebSocket socket, string sessionId, long dropped, CancellationToken ct)
    {
        var close = $$"""{"sessionId":"{{sessionId}}","reason":"stopped"}""";
        await probe.WriteFrameAsync(FrameSessionClose, Encoding.UTF8.GetBytes(close));
        await ReadUpstreamAsync(socket, WebSocketMessageType.Close, ct);

        var frame = await probe.ReadFrameAsync(ct).WaitAsync(ct);
        Assert.AreEqual(FrameClosed, frame.Type);
        using var closed = JsonDocument.Parse(frame.Payload);
        var root = closed.RootElement;
        Assert.AreEqual(sessionId, root.GetProperty("sessionId").GetString());
        Assert.AreEqual("completed", root.GetProperty("reason").GetString());
        Assert.AreEqual(dropped, root.GetProperty("inputDropped").GetInt64(), "Closed.inputDropped");
        Assert.AreEqual(0L, root.GetProperty("outputDropped").GetInt64(), "Closed.outputDropped");
    }

    private static async Task<WebSocket> OpenInputSocketAsync(
        ServeProbe probe, HttpListener listener, string sessionId, CancellationToken ct)
    {
        await probe.WriteFrameAsync(FrameSessionOpen, SessionOpenJson(sessionId));
        var context = await listener.GetContextAsync().WaitAsync(ct);
        var socket = (await context.AcceptWebSocketAsync(null).WaitAsync(ct)).WebSocket;
        try
        {
            await SendTextAsync(socket, """{"type":"session.created","session":{"id":"up-sess-1"}}""", ct);
            Assert.AreEqual("session.update", await ReadActionAsync(socket, ct));
            await SendTextAsync(socket, """{"type":"session.updated","session":{}}""", ct);
            var ready = await probe.ReadFrameAsync(ct).WaitAsync(ct);
            Assert.AreEqual(FrameReady, ready.Type);
            using var doc = JsonDocument.Parse(ready.Payload);
            Assert.AreEqual(sessionId, doc.RootElement.GetProperty("sessionId").GetString());
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static ValueTask SendTextAsync(WebSocket socket, string json, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json).AsMemory(), WebSocketMessageType.Text, true, ct);

    private static async Task<string> ReadActionAsync(WebSocket socket, CancellationToken ct) =>
        GetTypeOf(Encoding.UTF8.GetString(await ReadUpstreamAsync(socket, WebSocketMessageType.Text, ct)))!;

    // 不跳过任何消息。预期关闭时再收到 PCM、append 或重复控制消息都应失败，而非靠静默超时判定。
    private static async Task<byte[]> ReadUpstreamAsync(
        WebSocket socket, WebSocketMessageType expected, CancellationToken ct)
    {
        var buffer = new byte[8192]; // 足够容纳测试用的 3200 B 音频块、Base64 和控制消息。
        int length = 0;
        while (true)
        {
            var fragment = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
            Assert.AreEqual(expected, fragment.MessageType, "Unexpected upstream message");
            length += fragment.Count;
            if (fragment.EndOfMessage)
            {
                return buffer[..length];
            }
            Assert.IsTrue(length < buffer.Length, "Oversized upstream message");
        }
    }
}
