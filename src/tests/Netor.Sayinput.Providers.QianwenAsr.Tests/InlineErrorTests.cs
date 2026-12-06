using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.QianwenAsr.Tests;

/// <summary>
/// 识别过程中夹在 <c>result-generated</c> 里的错误必须报出来。
/// <para>
/// 背景：<c>qwen3-asr-flash-realtime</c> 被误配到本接口时，服务端每个音频帧都回一条
/// <c>result-generated</c>，但其 <c>payload.output.type</c> 是 <c>error</c>、<c>code</c> 是
/// <c>invalid_value</c>。它既不走 <c>task-failed</c>，也没有 <c>output.sentence</c>。
/// 早先 <c>PublishSentence</c> 只找 <c>output.sentence</c>，找不到就静默 return——
/// 错误被彻底吞掉，会话空转到收尾预算上限，上层只看到「一句都没识别出来」，
/// 面板报「这句没听清，靠近麦克风再说一遍」。用户照这个提示永远查不到真正原因。
/// </para>
/// <para>
/// 这里用本地假上游精确复现该报文序列：握手成功、<c>task-started</c> 正常、之后每帧回 error。
/// 断言适配子进程必须尽早给出 <c>Failed</c>（1009 配置无效），而不是拖到超时后报空结果。
/// </para>
/// </summary>
[TestClass]
public sealed class InlineErrorTests
{
    private const byte ProcessState = 0x80;
    private const byte Ready = 0x81;
    private const byte AudioChunk = 0x02;
    private const byte SessionEnd = 0x03;
    private const byte Failed = 0x84;

    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(15);

    [TestMethod]
    public async Task 识别过程中夹带的错误必须报为配置无效而不是空结果()
    {
        using var upstream = FakeQianwenUpstream.Start(sendInlineErrorOnAudio: true);
        using var file = ConfigFile.Write(endpoint: upstream.Endpoint);

        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        await probe.SendJsonAsync(0x01, ProbeHarness.SessionStart()).ConfigureAwait(false);
        Assert.IsNotNull(
            await probe.ReadUntilAsync(Ready, ShortWait).ConfigureAwait(false),
            "假上游握手正常，适配子进程应回 Ready");

        // 送一帧音频：假上游据此立刻回一条夹带 error 的 result-generated。
        await probe.SendFrameAsync(AudioChunk, new byte[1280]).ConfigureAwait(false);
        await probe.SendFrameAsync(SessionEnd, Array.Empty<byte>()).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(Failed, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        Assert.IsNotNull(failed, "上游在识别过程中报错时必须回 Failed，不能让整段转写静默落空");

        using var document = JsonDocument.Parse(failed!);
        var code = document.RootElement.GetProperty("code").GetInt32();

        Assert.AreEqual(
            1009,
            code,
            "这类错误只能靠改配置（换模型）解决，应报 1009 配置无效而不是 1003/1007；实际 " + code);

        Assert.IsTrue(
            upstream.InlineErrorCount >= 1,
            "假上游应至少下发过一条夹带 error 的 result-generated，否则本用例没测到目标分支");
    }

    [TestMethod]
    public async Task 连续多帧同一错误只上报一次()
    {
        // 上游逐帧重复同一个原因，全量转发会把界面与日志刷满（实测 200+ 条）。
        using var upstream = FakeQianwenUpstream.Start(sendInlineErrorOnAudio: true);
        using var file = ConfigFile.Write(endpoint: upstream.Endpoint);

        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        await probe.SendJsonAsync(0x01, ProbeHarness.SessionStart()).ConfigureAwait(false);
        Assert.IsNotNull(await probe.ReadUntilAsync(Ready, ShortWait).ConfigureAwait(false));

        // 连送三帧，假上游会对应回三条相同的 error。
        for (var i = 0; i < 3; i++)
        {
            await probe.SendFrameAsync(AudioChunk, new byte[1280]).ConfigureAwait(false);
        }

        await probe.SendFrameAsync(SessionEnd, Array.Empty<byte>()).ConfigureAwait(false);

        Assert.IsNotNull(await probe.ReadUntilAsync(Failed, TimeSpan.FromSeconds(20)).ConfigureAwait(false));

        // 第一帧之后就应该收尾：再往后不应出现第二条 Failed。
        // 等到会话关闭帧（0x85）为止，统计 Failed 条数必须为 1。
        var failedFrames = 1;
        while (true)
        {
            var next = await probe.ReadFrameAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            if (next is null)
            {
                break;
            }

            if (next.Value.Type == Failed)
            {
                failedFrames++;
            }

            if (next.Value.Type == 0x85)
            {
                break;
            }
        }

        Assert.AreEqual(1, failedFrames, "同一原因重复逐帧上报会把界面与日志刷满，只应报一次");
        Assert.IsTrue(upstream.InlineErrorCount >= 2, "假上游应连发过多条 error，才谈得上去重");
    }

    /// <summary>
    /// 最小千问实时识别假上游：完成 WebSocket 握手，回 <c>task-started</c>，
    /// 之后每收到一帧音频就回一条指定的 <c>result-generated</c>。
    /// </summary>
    private sealed class FakeQianwenUpstream : IDisposable
    {
        private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

        private readonly TcpListener _listener;
        private readonly bool _sendInlineErrorOnAudio;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;

        private int _inlineErrorCount;

        private FakeQianwenUpstream(bool sendInlineErrorOnAudio)
        {
            _sendInlineErrorOnAudio = sendInlineErrorOnAudio;
            _listener = new TcpListener(IPAddress.Loopback, port: 0);
            _listener.Start();
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        /// <summary>已下发的「夹带 error 的 result-generated」条数。</summary>
        public int InlineErrorCount => Volatile.Read(ref _inlineErrorCount);

        public string Endpoint
        {
            get
            {
                var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                return $"ws://127.0.0.1:{port}/inference";
            }
        }

        public static FakeQianwenUpstream Start(bool sendInlineErrorOnAudio) => new(sendInlineErrorOnAudio);

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    return;
                }

                _ = Task.Run(() => ServeAsync(client));
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();

                    // 1) 读握手请求头，取出 Sec-WebSocket-Key。
                    var key = await ReadHandshakeKeyAsync(stream).ConfigureAwait(false);
                    if (key is null)
                    {
                        return;
                    }

                    // 2) 回 101，完成握手。
                    var accept = Convert.ToBase64String(
                        SHA1.HashData(Encoding.ASCII.GetBytes(key + WebSocketGuid)));
                    var response =
                        "HTTP/1.1 101 Switching Protocols\r\n" +
                        "Upgrade: websocket\r\n" +
                        "Connection: Upgrade\r\n" +
                        "Sec-WebSocket-Accept: " + accept + "\r\n" +
                        "\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(response), _cts.Token).ConfigureAwait(false);
                    await stream.FlushAsync(_cts.Token).ConfigureAwait(false);

                    // 3) 读 run-task，回 task-started。
                    await ReadClientFrameAsync(stream).ConfigureAwait(false);
                    await SendTextAsync(stream, TaskStartedJson()).ConfigureAwait(false);

                    // 4) 之后每收到一帧二进制音频，就回一条夹带 error 的 result-generated。
                    while (!_cts.IsCancellationRequested)
                    {
                        var frame = await ReadClientFrameAsync(stream).ConfigureAwait(false);
                        if (frame is null)
                        {
                            return;
                        }

                        if (frame.Value.OpCode == 0x2 && _sendInlineErrorOnAudio)
                        {
                            Interlocked.Increment(ref _inlineErrorCount);
                            await SendTextAsync(stream, InlineErrorJson()).ConfigureAwait(false);
                        }

                        if (frame.Value.OpCode == 0x8)
                        {
                            return;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    // 上游收尾时的正常中断。
                }
            }
        }

        private static async Task<string?> ReadHandshakeKeyAsync(Stream stream)
        {
            var buffer = new byte[4096];
            var received = 0;
            while (received < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(received)).ConfigureAwait(false);
                if (read == 0)
                {
                    return null;
                }

                received += read;
                var text = Encoding.ASCII.GetString(buffer, 0, received);
                if (!text.Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (var line in text.Split("\r\n"))
                {
                    if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                    {
                        return line["Sec-WebSocket-Key:".Length..].Trim();
                    }
                }

                return null;
            }

            return null;
        }

        /// <summary>读一个完整的客户端帧（含 mask 解掩码）。</summary>
        private static async Task<(int OpCode, byte[] Payload)?> ReadClientFrameAsync(Stream stream)
        {
            var header = new byte[2];
            if (!await ReadExactAsync(stream, header).ConfigureAwait(false))
            {
                return null;
            }

            var opCode = header[0] & 0x0F;
            var masked = (header[1] & 0x80) != 0;
            long length = header[1] & 0x7F;

            if (length == 126)
            {
                var ext = new byte[2];
                if (!await ReadExactAsync(stream, ext).ConfigureAwait(false))
                {
                    return null;
                }

                length = (ext[0] << 8) | ext[1];
            }
            else if (length == 127)
            {
                var ext = new byte[8];
                if (!await ReadExactAsync(stream, ext).ConfigureAwait(false))
                {
                    return null;
                }

                length = 0;
                for (var i = 0; i < 8; i++)
                {
                    length = (length << 8) | ext[i];
                }
            }

            var mask = Array.Empty<byte>();
            if (masked)
            {
                mask = new byte[4];
                if (!await ReadExactAsync(stream, mask).ConfigureAwait(false))
                {
                    return null;
                }
            }

            var payload = new byte[length];
            if (length > 0 && !await ReadExactAsync(stream, payload).ConfigureAwait(false))
            {
                return null;
            }

            if (masked)
            {
                for (var i = 0; i < payload.Length; i++)
                {
                    payload[i] ^= mask[i % 4];
                }
            }

            return (opCode, payload);
        }

        private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer)
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset)).ConfigureAwait(false);
                if (read == 0)
                {
                    return false;
                }

                offset += read;
            }

            return true;
        }

        /// <summary>发一个不掩码的文本帧（服务端→客户端按协议不掩码）。</summary>
        private static async Task SendTextAsync(Stream stream, string json)
        {
            var payload = Encoding.UTF8.GetBytes(json);
            using var frame = new MemoryStream(payload.Length + 10);
            frame.WriteByte(0x81);

            if (payload.Length < 126)
            {
                frame.WriteByte((byte)payload.Length);
            }
            else
            {
                frame.WriteByte(126);
                frame.WriteByte((byte)(payload.Length >> 8));
                frame.WriteByte((byte)(payload.Length & 0xFF));
            }

            frame.Write(payload);

            await stream.WriteAsync(frame.ToArray()).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        private static string TaskStartedJson() =>
            "{\"header\":{\"task_id\":\"t\",\"event\":\"task-started\",\"attributes\":{}},\"payload\":{}}";

        /// <summary>
        /// 与真实上游同形：<c>header.event</c> 仍是 <c>result-generated</c>，
        /// 错误藏在 <c>payload.output.type=error</c>。没有 <c>output.sentence</c>。
        /// </summary>
        private static string InlineErrorJson() =>
            "{\"header\":{\"task_id\":\"t\",\"event\":\"result-generated\",\"attributes\":{}}," +
            "\"payload\":{\"output\":{\"event_id\":\"e1\",\"type\":\"error\"," +
            "\"error\":{\"type\":\"invalid_request_error\",\"code\":\"invalid_value\"," +
            "\"message\":\"Invalid value: ''.\",\"param\":\"type\"}}}}";

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();

            try
            {
                _acceptLoop.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // 已取消。
            }

            _cts.Dispose();
        }
    }
}
