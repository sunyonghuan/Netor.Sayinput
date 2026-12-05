using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.QianwenAsr.Tests;

/// <summary>
/// 用本机回环 WebSocket 冒充百炼服务端，验证 <c>run-task</c> 报文与
/// <c>result-generated</c> → <c>Partial</c>/<c>Final</c> 的映射（03 §5.5–§5.6）。
/// 全程只连 <c>127.0.0.1</c>，不访问真实服务、不产生计费。
/// </summary>
[TestClass]
public sealed class QianwenProtocolTests
{
    private const byte SessionStart = 0x01;
    private const byte AudioChunk = 0x02;
    private const byte SessionEnd = 0x03;

    private const byte Ready = 0x81;
    private const byte Partial = 0x82;
    private const byte Final = 0x83;
    private const byte Closed = 0x85;

    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(20);

    [TestMethod]
    public async Task run_task带上模型与音频参数并按句下发帧()
    {
        await using var server = await FakeQianwenServer.StartAsync().ConfigureAwait(false);
        using var config = ConfigFile.Write(
            endpoint: server.Endpoint,
            language: "zh",
            drainTimeoutMs: 800);

        await using var probe = ProbeHarness.Start(config.FilePath);
        await probe.ReadUntilAsync(0x80, SessionTimeout).ConfigureAwait(false);

        await probe.SendJsonAsync(SessionStart, ProbeHarness.SessionStart(hotwords: ["Sayinput"]))
            .ConfigureAwait(false);

        var ready = await probe.ReadUntilAsync(Ready, SessionTimeout).ConfigureAwait(false);
        Assert.IsNotNull(ready, "task-started 之后必须回 Ready");

        var runTask = await server.WaitForRunTaskAsync(SessionTimeout).ConfigureAwait(false);
        Assert.IsNotNull(runTask, "服务端应收到 run-task");

        using (var document = JsonDocument.Parse(runTask!))
        {
            var payload = document.RootElement.GetProperty("payload");
            Assert.AreEqual("asr", payload.GetProperty("task").GetString());
            Assert.AreEqual("qwen-audio-3.1-asr-flash-message", payload.GetProperty("model").GetString());

            var parameters = payload.GetProperty("parameters");
            Assert.AreEqual("pcm", parameters.GetProperty("format").GetString());
            Assert.AreEqual(16000, parameters.GetProperty("sample_rate").GetInt32());
            Assert.IsTrue(parameters.GetProperty("intermediate_result_enabled").GetBoolean());
            Assert.AreEqual("zh", parameters.GetProperty("language").GetString());
            Assert.AreEqual(4, parameters.GetProperty("vocabulary").GetProperty("Sayinput").GetInt32());
        }

        var closeReason = await DriveConversationAsync(probe, server).ConfigureAwait(false);
        Assert.AreEqual("completed", closeReason);
    }

    [TestMethod]
    public async Task 分片下发的报文不会被截断()
    {
        await using var server = await FakeQianwenServer.StartAsync(chunked: true).ConfigureAwait(false);
        using var config = ConfigFile.Write(endpoint: server.Endpoint, drainTimeoutMs: 800);

        await using var probe = ProbeHarness.Start(config.FilePath);
        await probe.ReadUntilAsync(0x80, SessionTimeout).ConfigureAwait(false);
        await probe.SendJsonAsync(SessionStart, ProbeHarness.SessionStart()).ConfigureAwait(false);

        Assert.IsNotNull(
            await probe.ReadUntilAsync(Ready, SessionTimeout).ConfigureAwait(false),
            "分片下发时也必须能建连");

        var closeReason = await DriveConversationAsync(probe, server).ConfigureAwait(false);
        Assert.AreEqual("completed", closeReason);
    }

    [TestMethod]
    public async Task 未带语言的会话不上送language字段()
    {
        await using var server = await FakeQianwenServer.StartAsync().ConfigureAwait(false);
        using var config = ConfigFile.Write(endpoint: server.Endpoint, language: "auto", drainTimeoutMs: 800);

        await using var probe = ProbeHarness.Start(config.FilePath);
        await probe.ReadUntilAsync(0x80, SessionTimeout).ConfigureAwait(false);
        await probe.SendJsonAsync(SessionStart, ProbeHarness.SessionStart()).ConfigureAwait(false);

        Assert.IsNotNull(
            await probe.ReadUntilAsync(Ready, SessionTimeout).ConfigureAwait(false),
            "auto 表示不提示语种，仍然可以建连");

        var runTask = await server.WaitForRunTaskAsync(SessionTimeout).ConfigureAwait(false);
        Assert.IsNotNull(runTask);

        using var document = JsonDocument.Parse(runTask!);
        var parameters = document.RootElement.GetProperty("payload").GetProperty("parameters");
        Assert.IsFalse(
            parameters.TryGetProperty("language", out _),
            "language=auto 时不得上送 language 字段");
    }

    /// <summary>推三帧音频后收尾，收集 Partial / Final 并返回 Closed 的 reason。</summary>
    private static async Task<string?> DriveConversationAsync(ProbeHarness probe, FakeQianwenServer server)
    {
        server.BeginScript();

        for (var i = 0; i < 3; i++)
        {
            await probe.SendFrameAsync(AudioChunk, new byte[1280]).ConfigureAwait(false);
        }

        await probe.SendFrameAsync(SessionEnd, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);

        var segments = new List<(int SegmentId, string Text)>();
        var finals = new List<(int SegmentId, string Text)>();
        string? closed = null;

        var deadline = DateTime.UtcNow + SessionTimeout;
        while (DateTime.UtcNow < deadline)
        {
            (byte Type, byte[] Payload)? frame;
            try
            {
                frame = await probe.ReadFrameAsync(deadline - DateTime.UtcNow).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                break;
            }

            if (frame is null)
            {
                break;
            }

            var json = Encoding.UTF8.GetString(frame.Value.Payload);
            switch (frame.Value.Type)
            {
                case Partial:
                    segments.Add(ReadSegment(json));
                    break;

                case Final:
                    finals.Add(ReadSegment(json));
                    break;

                case Closed:
                    closed = json;
                    break;
            }

            if (closed is not null)
            {
                break;
            }
        }

        Assert.IsNotNull(closed, "必须收到 Closed");
        Assert.IsTrue(segments.Count >= 3, "中间结果必须变成 Partial");
        Assert.IsTrue(finals.Count >= 2, "两句终稿都应到达");

        // 快照语义：第 2 条 Partial 必须是第 1 条的完整扩展，不是增量片段。
        Assert.AreEqual("今天下午三点", segments[0].Text);
        Assert.AreEqual("今天下午三点开会", segments[1].Text);
        Assert.AreEqual(0, segments[0].SegmentId);
        Assert.AreEqual(0, segments[1].SegmentId);
        Assert.AreEqual(1, segments[2].SegmentId);

        Assert.AreEqual("今天下午三点开会。", finals[0].Text);
        Assert.AreEqual("记得带上季度报告。", finals[1].Text);

        using var closedDocument = JsonDocument.Parse(closed);
        Assert.AreEqual(3, closedDocument.RootElement.GetProperty("audioChunks").GetInt32());
        return closedDocument.RootElement.GetProperty("reason").GetString();
    }

    private static (int SegmentId, string Text) ReadSegment(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        return (root.GetProperty("segmentId").GetInt32(), root.GetProperty("text").GetString() ?? string.Empty);
    }
}

/// <summary>
/// 本机回环的假服务端：实现 run-task / finish-task 与四类下行事件，
/// 用来验证适配器的报文与映射，不涉真实上游。
/// </summary>
internal sealed class FakeQianwenServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly bool _chunked;
    private readonly TaskCompletionSource<string> _runTask =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _scriptGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task? _loop;

    private FakeQianwenServer(bool chunked) => _chunked = chunked;

    public string Endpoint { get; private set; } = string.Empty;

    public static Task<FakeQianwenServer> StartAsync(bool chunked = false)
    {
        // 随机端口会和其他测试 / 本机服务撞车，HttpListener.Start 直接抛异常。
        // 换端口重试几次，比让用例偶发失败稳定。
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var server = new FakeQianwenServer(chunked);
            var port = Random.Shared.Next(20000, 60000);

            try
            {
                server._listener.Prefixes.Add($"http://127.0.0.1:{port}/inference/");
                server._listener.Start();
            }
            catch (HttpListenerException)
            {
                server._listener.Close();
                continue;
            }

            server.Endpoint = $"ws://127.0.0.1:{port}/inference";
            server._loop = Task.Run(() => server.AcceptLoopAsync(server._cts.Token));
            return Task.FromResult(server);
        }

        throw new InvalidOperationException("未能在 10 次尝试内绑定回环端口");
    }

    /// <summary>run-task 报文原文；超时返回 null。</summary>
    public async Task<string?> WaitForRunTaskAsync(TimeSpan timeout)
    {
        var finished = await Task.WhenAny(_runTask.Task, Task.Delay(timeout)).ConfigureAwait(false);
        return finished == _runTask.Task ? await _runTask.Task.ConfigureAwait(false) : null;
    }

    /// <summary>允许下发转写脚本（收到 SessionEnd 之后才发终稿）。</summary>
    public void BeginScript() => _scriptGate.TrySetResult();

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var context = await _listener.GetContextAsync().ConfigureAwait(false);
                _ = Task.Run(() => HandleAsync(context, cancellationToken), CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or OperationCanceledException)
        {
            // 关闭时的正常中断。
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        if (!context.Request.IsWebSocketRequest)
        {
            context.Response.StatusCode = 400;
            context.Response.Close();
            return;
        }

        var wsContext = await context.AcceptWebSocketAsync(null).ConfigureAwait(false);
        using var socket = wsContext.WebSocket;

        var buffer = new byte[16 * 1024];
        var finished = false;

        while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                break;
            }

            if (result.MessageType == WebSocketMessageType.Binary)
            {
                continue;
            }

            var text = Encoding.UTF8.GetString(buffer, 0, result.Count);
            using var document = JsonDocument.Parse(text);
            var action = document.RootElement.GetProperty("header").GetProperty("action").GetString();

            if (action == "run-task")
            {
                _runTask.TrySetResult(text);
                await SendAsync(socket, "{\"header\":{\"event\":\"task-started\"},\"payload\":{}}", cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            if (action != "finish-task")
            {
                continue;
            }

            // 等客户端把音频推完再下发转写：真实服务端也是按音频节奏判句。
            await _scriptGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            finished = true;
            break;
        }

        if (!finished)
        {
            await CloseAsync(socket).ConfigureAwait(false);
            return;
        }

        foreach (var line in TranscriptScript())
        {
            await SendAsync(socket, line, cancellationToken).ConfigureAwait(false);
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }

        await SendAsync(
            socket,
            "{\"header\":{\"event\":\"task-finished\"},\"payload\":{}}",
            cancellationToken).ConfigureAwait(false);

        await CloseAsync(socket).ConfigureAwait(false);
    }

    private static IEnumerable<string> TranscriptScript()
    {
        // 第 1 句给两条覆盖式快照：验证 partial=snapshot 不会被当成增量拼接。
        yield return Sentence("result-generated", 0, "今天下午三点", sentenceEnd: false);
        yield return Sentence("result-generated", 0, "今天下午三点开会", sentenceEnd: false);
        yield return Sentence("result-generated", 0, "今天下午三点开会。", sentenceEnd: true);
        yield return Sentence("result-generated", 1, "记得带上", sentenceEnd: false);
        yield return Sentence("result-generated", 1, "记得带上季度报告。", sentenceEnd: true);
    }

    private static string Sentence(string @event, int sentenceId, string text, bool sentenceEnd) =>
        JsonSerializer.Serialize(new
        {
            header = new { @event },
            payload = new
            {
                output = new
                {
                    sentence = new
                    {
                        sentence_id = sentenceId,
                        sentence_end = sentenceEnd,
                        text,
                    },
                },
            },
        });

    /// <summary>可选分片下发：把报文拦腰截成两条 WebSocket 消息，验证客户端会拼到 EndOfMessage。</summary>
    private async Task SendAsync(WebSocket socket, string json, CancellationToken cancellationToken)
    {
        if (!_chunked || json.Length < 20)
        {
            await socket.SendAsync(
                Encoding.UTF8.GetBytes(json),
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(json);
        var half = bytes.Length / 2;

        await socket.SendAsync(
            new ReadOnlyMemory<byte>(bytes, 0, half),
            WebSocketMessageType.Text,
            endOfMessage: false,
            cancellationToken).ConfigureAwait(false);

        await socket.SendAsync(
            new ReadOnlyMemory<byte>(bytes, half, bytes.Length - half),
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task CloseAsync(WebSocket socket)
    {
        if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // 已断开。
        }
    }

    public async ValueTask DisposeAsync()
    {
        _scriptGate.TrySetResult();
        await _cts.CancelAsync().ConfigureAwait(false);

        try
        {
            _listener.Stop();
            _listener.Close();
        }
        catch (ObjectDisposedException)
        {
            // 已关闭。
        }

        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or OperationCanceledException or ObjectDisposedException)
            {
                // 关闭时的正常中断。
            }
        }

        _cts.Dispose();
    }
}
