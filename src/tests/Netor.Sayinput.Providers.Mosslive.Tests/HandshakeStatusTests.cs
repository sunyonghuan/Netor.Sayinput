using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.Mosslive.Tests;

/// <summary>
/// 握手拒绝的状态码映射（03 §5.7）：401/403 必须落到 1002 鉴权失败，不能退化成 1001「无法连接」。
/// <para>
/// .NET 10 的 <c>ClientWebSocket</c> 在握手失败时抛 <c>WebSocketException(NotAWebSocket)</c>，
/// <c>InnerException</c> 为 null，状态码只写在消息文本里。早先的实现只读内层
/// <c>HttpRequestException</c>，于是所有握手拒绝都变成 1001 —— 用户照着「检查地址、网络或代理」
/// 排查，永远查不到真正原因。这个用例用本地假上游固定住这条映射。
/// </para>
/// </summary>
[TestClass]
public sealed class HandshakeStatusTests
{
    private const byte ProcessState = 0x80;
    private const byte Failed = 0x84;
    private const byte SessionStart = 0x01;

    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task 握手返回401时报鉴权失败而非无法连接()
    {
        using var upstream = RejectingUpstream.Start(HttpStatusCode.Unauthorized);
        using var file = ConfigFile.Write(endpoint: upstream.Endpoint);

        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        await probe.SendJsonAsync(SessionStart, ProbeHarness.SessionStart()).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(Failed, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        Assert.IsNotNull(failed, "握手被拒时必须回 Failed");

        using var document = JsonDocument.Parse(failed!);
        var code = document.RootElement.GetProperty("code").GetInt32();

        Assert.AreEqual(1002, code, "401 应映射为 1002 鉴权失败，实际 " + code);
    }

    [TestMethod]
    public async Task 握手返回403时报鉴权失败()
    {
        using var upstream = RejectingUpstream.Start(HttpStatusCode.Forbidden);
        using var file = ConfigFile.Write(endpoint: upstream.Endpoint);

        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        await probe.SendJsonAsync(SessionStart, ProbeHarness.SessionStart()).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(Failed, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        Assert.IsNotNull(failed, "握手被拒时必须回 Failed");

        using var document = JsonDocument.Parse(failed!);
        Assert.AreEqual(1002, document.RootElement.GetProperty("code").GetInt32());
    }

    [TestMethod]
    public async Task 握手返回500时仍报无法连接()
    {
        // 反向用例：不要为了修 401 把所有握手失败都说成鉴权问题。
        using var upstream = RejectingUpstream.Start(HttpStatusCode.InternalServerError);
        using var file = ConfigFile.Write(endpoint: upstream.Endpoint);

        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        await probe.SendJsonAsync(SessionStart, ProbeHarness.SessionStart()).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(Failed, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        Assert.IsNotNull(failed, "握手被拒时必须回 Failed");

        using var document = JsonDocument.Parse(failed!);
        Assert.AreEqual(1001, document.RootElement.GetProperty("code").GetInt32());
    }

    /// <summary>
    /// 最小假上游：只完成 TCP accept 并回一段带状态码的 HTTP 响应，
    /// 让 <c>ClientWebSocket</c> 在握手阶段拿到真实的状态码拒绝。
    /// </summary>
    private sealed class RejectingUpstream : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly HttpStatusCode _status;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;

        private RejectingUpstream(HttpStatusCode status)
        {
            _status = status;
            _listener = new TcpListener(IPAddress.Loopback, port: 0);
            _listener.Start();
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        /// <summary>指向本机假上游的 <c>ws://</c> 地址。</summary>
        public string Endpoint
        {
            get
            {
                var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                return $"ws://127.0.0.1:{port}/realtime";
            }
        }

        public static RejectingUpstream Start(HttpStatusCode status) => new(status);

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

                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            var stream = client.GetStream();

                            // 读掉握手请求头，避免对端在写响应时收到 RST。
                            var buffer = new byte[2048];
                            var received = 0;
                            while (received < buffer.Length)
                            {
                                var read = await stream.ReadAsync(buffer.AsMemory(received), _cts.Token)
                                    .ConfigureAwait(false);
                                if (read == 0)
                                {
                                    return;
                                }

                                received += read;
                                var text = Encoding.ASCII.GetString(buffer, 0, received);
                                if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
                                {
                                    break;
                                }
                            }

                            var reason = _status == HttpStatusCode.Unauthorized ? "Unauthorized" : "Rejected";
                            var response =
                                "HTTP/1.1 " + (int)_status + " " + reason + "\r\n" +
                                "Content-Length: 0\r\n" +
                                "Connection: close\r\n" +
                                "\r\n";
                            var bytes = Encoding.ASCII.GetBytes(response);
                            await stream.WriteAsync(bytes, _cts.Token).ConfigureAwait(false);
                            await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
                        {
                            // 上游收尾时的正常中断。
                        }
                    }
                });
            }
        }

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
