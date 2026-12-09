using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

/// <summary>
/// 本地假上游 WebSocket 服务器夹具：用 <see cref="HttpListener"/> 监听回环地址，
/// 通过 <see cref="HttpListenerContext.AcceptWebSocketAsync"/> 升级为 WebSocket 服务端，
/// 模拟MOSS realtime 上游。仅供测试使用，不连接真实服务、不产生计费。
/// </summary>
internal sealed class FakeUpstreamServer : IAsyncDisposable
{
    /// <summary>单条文本消息的字节上限（4 MiB），防止失控消息耗尽内存。</summary>
    private const int MaxMessageBytes = 4 * 1024 * 1024;

    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _loopCts = new();
    private readonly TaskCompletionSource<WebSocket> _acceptTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _receiveGate = new(1, 1);
    private readonly MemoryStream _messageBuffer = new();
    private readonly Queue<string> _completed = new();
    private readonly byte[] _readBuffer = new byte[16 * 1024];
    private readonly Task _acceptLoop;
    private WebSocket? _socket;
    private int _disposed;

    /// <summary>
    /// 形如 "ws://127.0.0.1:{port}/" 的上游地址，供写入 provider --config 的 endpoint。
    /// QwenConfig.BuildUri 会追加 ?model=... 查询串，HttpListener 会忽略查询串。
    /// </summary>
    public string Endpoint { get; }

    private FakeUpstreamServer(HttpListener listener, string endpoint)
    {
        _listener = listener;
        Endpoint = endpoint;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_loopCts.Token));
    }

    /// <summary>
    /// 选取随机可用端口（先用 <see cref="TcpListener"/> 探测后释放），
    /// 启动 HttpListener 监听并后台运行接受循环。
    /// </summary>
    public static Task<FakeUpstreamServer> StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        return Task.FromResult(new FakeUpstreamServer(listener, $"ws://127.0.0.1:{port}/"));
    }

    /// <summary>返回已升级的服务端 WebSocket；连接建立前异步等待。</summary>
    public Task<WebSocket> AcceptAsync(CancellationToken ct) => _acceptTcs.Task.WaitAsync(ct);

    /// <summary>
    /// 从服务端 socket 拼出完整一条文本消息并返回 UTF-8 字符串。
    /// 循环 ReceiveAsync 直到 EndOfMessage；二进制消息跳过继续读；
    /// Close 消息抛 <see cref="EndOfStreamException"/>；超过 4 MiB 抛异常防失控。
    /// 内部维护半条消息缓冲与已读未消费队列，多次调用不丢字节。
    /// </summary>
    public async Task<string> ReceiveTextAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new InvalidOperationException("假上游服务器已释放。");
        }

        await _receiveGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_completed.Count > 0)
            {
                return _completed.Dequeue();
            }

            WebSocket socket = await AcceptAsync(ct).ConfigureAwait(false);
            while (true)
            {
                ValueWebSocketReceiveResult result = await socket
                    .ReceiveAsync(_readBuffer.AsMemory(), ct)
                    .ConfigureAwait(false);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new EndOfStreamException("上游连接已关闭。");
                }

                if (result.Count > 0)
                {
                    if (_messageBuffer.Length + result.Count > MaxMessageBytes)
                    {
                        throw new InvalidOperationException("文本消息超过 4 MiB 上限。");
                    }

                    _messageBuffer.Write(_readBuffer, 0, result.Count);
                }

                if (!result.EndOfMessage)
                {
                    continue;
                }

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    // 二进制消息整条丢弃，继续读下一条。
                    _messageBuffer.SetLength(0);
                    continue;
                }

                string text = Encoding.UTF8.GetString(
                    _messageBuffer.GetBuffer(), 0, (int)_messageBuffer.Length);
                _messageBuffer.SetLength(0);
                _completed.Enqueue(text);
                return _completed.Dequeue();
            }
        }
        finally
        {
            _receiveGate.Release();
        }
    }

    /// <summary>把一段 JSON 作为整条文本帧发送（Text，endOfMessage:true）。</summary>
    public async Task SendTextAsync(string json, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new InvalidOperationException("假上游服务器已释放。");
        }

        WebSocket socket = await AcceptAsync(ct).ConfigureAwait(false);
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        await socket
            .SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, endOfMessage: true, ct)
            .ConfigureAwait(false);
    }

    /// <summary>服务端发送 Close 帧（NormalClosure），尽力而为，吞掉一切异常。</summary>
    public async Task CloseAsync()
    {
        try
        {
            WebSocket? socket = _socket;
            if (socket is { State: WebSocketState.Open or WebSocketState.CloseReceived })
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket
                    .CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // 尽力而为：关闭失败不影响测试收尾。
        }
    }

    /// <summary>停止监听、关闭 socket 并释放资源；幂等，吞掉关闭过程中的异常。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _loopCts.Cancel();
        }
        catch (Exception)
        {
            // 忽略。
        }

        try
        {
            _listener.Close();
        }
        catch (Exception)
        {
            // 忽略。
        }

        try
        {
            await _acceptLoop.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 忽略。
        }

        try
        {
            _socket?.Dispose();
        }
        catch (Exception)
        {
            // 忽略。
        }

        _receiveGate.Dispose();
        _messageBuffer.Dispose();
        _loopCts.Dispose();
    }

    /// <summary>
    /// 后台接受循环：持续 accept 直到取消；只把首个 WebSocket 连接交给 AcceptAsync，
    /// 后续升级的连接直接丢弃。任何异常（HttpListenerException/ObjectDisposedException 等）静默退出。
    /// </summary>
    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                HttpListenerContext context = await _listener.GetContextAsync().ConfigureAwait(false);
                if (!context.Request.IsWebSocketRequest)
                {
                    context.Response.StatusCode = 400;
                    context.Response.Close();
                    continue;
                }

                HttpListenerWebSocketContext wsContext = await context
                    .AcceptWebSocketAsync(subProtocol: null)
                    .ConfigureAwait(false);

                if (_acceptTcs.Task.IsCompleted)
                {
                    wsContext.WebSocket.Dispose();
                    continue;
                }

                _socket = wsContext.WebSocket;
                _acceptTcs.TrySetResult(wsContext.WebSocket);
            }
        }
        catch (Exception)
        {
            // 监听停止或释放导致的异常：静默退出。
        }
        finally
        {
            _acceptTcs.TrySetException(
                new InvalidOperationException("监听已停止，未接受到 WebSocket 连接。"));
        }
    }
}