using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// 上游连接配置快照（endpoint / apiKey / model / voiceId / instructions）。与 <c>RealtimeSession</c> 的私有嵌套
/// ProviderConfig 同构；因其为 private 无法跨文件复用且本批不改骨架文件，故在此独立定义。apiKey 只进握手请求头，不得进日志与异常。
/// </summary>
internal sealed record MossConfig(
    string? Endpoint,
    string? ApiKey,
    string? Model,
    string? VoiceId,
    string? Instructions)
{
    /// <summary>MOSS realtime 默认端点；endpoint 可覆盖基址，model 始终拼查询串。</summary>
    public const string DefaultEndpoint = "wss://api.mosi.cn/v1/realtime";

    /// <summary>构造握手 URI：基址 + model 查询参数（值经 URL 转义）；调用前须保证 Model 非空。</summary>
    public Uri BuildUri()
    {
        var baseUri = string.IsNullOrWhiteSpace(Endpoint) ? DefaultEndpoint : Endpoint.Trim();
        var separator = baseUri.Contains('?') ? '&' : '?';
        return new Uri(baseUri + separator + "model=" + Uri.EscapeDataString(Model!));
    }
}

/// <summary>
/// MOSS realtime 上游 WebSocket 客户端：建连鉴权 → <c>attach_session</c> / <c>session_attached</c> →
/// <c>session.update</c> / <c>session.updated</c> 就绪；上行音频二进制帧直发 PCM，麦克风走 <c>mic_state</c>，
/// 换音色走 <c>change_voice</c>，工具结果走 <c>conversation.item.create</c>，关闭走 <c>session.close</c>。
/// 本批接收循环只做最小分发（完成确认 TCS + 回调 OnEvent / OnBinaryAudio），详细映射由 Events 批经 MapEvent 接入。
/// </summary>
internal sealed partial class MossUpstreamClient : IAsyncDisposable
{
    /// <summary>建连与各确认（session_attached / updated / voice_changed / closed）各限时 5 s。</summary>
    // WebSocket 握手 + attach_session + session.updated 在网络波动下可能超过 5 秒；
    // 实测同一配置连续两次 serve，第二次 5 秒内未完成握手而失败，故放宽到 15 秒。
    private static readonly TimeSpan AckTimeout = TimeSpan.FromSeconds(15);

    /// <summary>工具结果 ACK（conversation.item.created）限时 500 ms：超时只记警告不抛。</summary>
    private static readonly TimeSpan ToolAckTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>单条下行消息上限 4 MiB：超限视为异常连接，防失控分配。</summary>
    private const int MaxMessageBytes = 4 * 1024 * 1024;

    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private readonly TaskCompletionSource _attached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _updated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _voiceChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _toolAck = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task? _receiveLoop;
    private int _disposed;

    /// <summary>上游会话标识：来自 <c>session_attached</c> 的 <c>data.session_id</c>；未建连时为 null。</summary>
    internal string? SessionId { get; private set; }

    /// <summary>
    /// 事件出口：解析出 <c>type</c> 后同步回调（eventType, 完整事件 JSON）。payload 依附本次解析的 JsonDocument，回调内须同步消费或 Clone()，不得留存引用。
    /// </summary>
    internal Action<string, JsonElement>? OnEvent { get; set; }

    /// <summary>
    /// 二进制下行音频出口：完整二进制消息回调一次；内存依附接收缓冲，回调内须同步消费或拷贝。本批调用方仅计数丢弃，播放留 b 批。
    /// </summary>
    internal Action<ReadOnlyMemory<byte>>? OnBinaryAudio { get; set; }

    /// <summary>断连出口：WebSocketException / 服务端 Close / 消息超限时回调一次，参数为脱敏原因。</summary>
    internal Action<string>? OnDisconnected { get; set; }

    /// <summary>
    /// 建连后先启动接收循环，再发 <c>attach_session</c> 并等待 <c>session_attached</c>（保存 data.session_id）。失败抛 <see cref="InvalidOperationException"/>（不含凭据）；调用方取消时抛 <see cref="OperationCanceledException"/>。
    /// </summary>
    public async Task ConnectAsync(MossConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(config.ApiKey) || string.IsNullOrWhiteSpace(config.Model))
            throw new InvalidOperationException("上游配置缺少 apiKey 或 model");

        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        handshake.CancelAfter(AckTimeout);
        try
        {
            // API Key 只放握手请求头；异常消息统一改写，避免携带请求细节。
            _socket.Options.SetRequestHeader("Authorization", "Bearer " + config.ApiKey);
            await _socket.ConnectAsync(config.BuildUri(), handshake.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new InvalidOperationException("连接上游实时服务失败或超时");
        }

        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 外部取消（如主程序关闭管道）：同样转成建连失败，确保调用方能发 Failed+Closed 收尾，
            // 否则异常会穿出 OpenUpstreamAsync 的 catch，会话既无 Failed 也无 Ready，悬空到超时。
            throw new InvalidOperationException("连接上游实时服务失败或超时（已取消）");
        }

        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_lifetime.Token), CancellationToken.None);
        await SendJsonAsync("attach_session", static _ => { }, handshake.Token).ConfigureAwait(false);
        await AwaitAckAsync(_attached.Task, AckTimeout, "上游未在时限内返回 session_attached", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>等待确认 TCS：超时抛 <see cref="InvalidOperationException"/>；TCS 带异常时原样抛出。</summary>
    private static async Task AwaitAckAsync(Task ack, TimeSpan timeout, string timeoutMessage, CancellationToken cancellationToken)
    {
        var finished = await Task.WhenAny(ack, Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);
        if (finished != ack)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(timeoutMessage);
        }
        await ack.ConfigureAwait(false);
    }

    /// <summary>
    /// 下发 <c>session.update</c>（voice / instructions / tools）并等 <c>session.updated</c>。tools 为 SessionOpen.tools 透传数组，MOSS 平铺为 <c>{type:"function", name, description, parameters}</c>（无嵌套 function 对象）；<c>data.error</c> 非空时接收循环置异常（消息含 error.code，不含凭据）。
    /// </summary>
    public async Task SendSessionUpdateAsync(
        string? voiceId, JsonElement tools, string? instructions, CancellationToken cancellationToken)
    {
        // 先换新的确认 TCS 再发送，避免命中上一轮的 session.updated。
        _updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await SendJsonAsync("session.update", writer =>
        {
            writer.WriteStartObject("session");
            if (!string.IsNullOrWhiteSpace(voiceId))
            {
                writer.WriteString("voice", voiceId);
            }
            if (!string.IsNullOrWhiteSpace(instructions))
            {
                writer.WriteString("instructions", instructions);
            }
            writer.WritePropertyName("tools");
            writer.WriteStartArray();
            if (tools.ValueKind == JsonValueKind.Array)
            {
                foreach (var tool in tools.EnumerateArray())
                {
                    writer.WriteStartObject();
                    writer.WriteString("type", "function");
                    writer.WriteString("name", tool.GetProperty("name").GetString());
                    writer.WriteString("description", tool.GetProperty("description").GetString());
                    writer.WritePropertyName("parameters");
                    tool.GetProperty("parameters").WriteTo(writer);
                    writer.WriteEndObject(); // tool
                }
            }
            writer.WriteEndArray();
            writer.WriteEndObject(); // session
        }, cancellationToken).ConfigureAwait(false);
        await AwaitAckAsync(_updated.Task, AckTimeout, "上游未在时限内确认 session.updated", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>打开麦克风上行：<c>mic_state</c>（enabled=true），无确认等待。</summary>
    public Task EnableMicAsync(CancellationToken cancellationToken) =>
        SendJsonAsync("mic_state", writer => writer.WriteBoolean("enabled", true), cancellationToken);

    /// <summary>CLI 试会话触发一轮回复：response.create 携 response.instructions（1c 实测三选一必填，纯正弦不触发 VAD）。</summary>
    public Task SendResponseCreateAsync(string instructions, CancellationToken cancellationToken) =>
        SendJsonAsync("response.create", writer =>
        {
            writer.WriteStartObject("response");
            writer.WriteString("instructions", instructions);
            writer.WriteEndObject();
        }, cancellationToken);

    /// <summary>上送一帧 PCM16 / 16 kHz / 单声道裸音频：WebSocket 二进制帧直发，不做 Base64。</summary>
    public async Task SendAudioAsync(ReadOnlyMemory<byte> pcm16, CancellationToken cancellationToken)
    {
        if (_socket.State != WebSocketState.Open) throw new InvalidOperationException("上游实时连接已断开");
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(pcm16, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken).ConfigureAwait(false);
        }
        finally { _sendLock.Release(); }
    }

    /// <summary>
    /// 回送工具结果：<c>conversation.item.create</c>（item 为 function_call_output / call_id / output），等 <c>conversation.item.created</c> 500 ms；超时只记 stderr 警告不抛。
    /// </summary>
    public async Task SendToolOutputAsync(string callId, string outputJson, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(callId);
        ArgumentNullException.ThrowIfNull(outputJson);
        _toolAck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await SendJsonAsync("conversation.item.create", writer =>
        {
            writer.WriteStartObject("item");
            writer.WriteString("type", "function_call_output");
            writer.WriteString("call_id", callId);
            writer.WriteString("output", outputJson);
            writer.WriteEndObject();
        }, cancellationToken).ConfigureAwait(false);
        var finished = await Task.WhenAny(_toolAck.Task, Task.Delay(ToolAckTimeout, cancellationToken)).ConfigureAwait(false);
        if (finished != _toolAck.Task)
        {
            Console.Error.WriteLine("[MossLiveRealtime] conversation.item.created 确认超时（500 ms），继续会话");
            _ = _toolAck.Task.ContinueWith(static t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    /// <summary>切换音色：<c>change_voice</c>（voice_name）→ 等 <c>voice_changed</c>（5 s）。</summary>
    public async Task ChangeVoiceAsync(string voiceId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(voiceId);
        _voiceChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await SendJsonAsync("change_voice", writer => writer.WriteString("voice_name", voiceId), cancellationToken).ConfigureAwait(false);
        await AwaitAckAsync(_voiceChanged.Task, AckTimeout, "上游未在时限内确认 voice_changed", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 优雅关闭：发 <c>session.close</c> → 等 <c>session.closed</c>（5 s，超时放弃等待）→ Close 帧（CloseOutputAsync，300 ms），余下由 Dispose 收尾。
    /// </summary>
    public async Task CloseAsync()
    {
        if (_socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
            return;
        try
        {
            await SendJsonAsync("session.close", static _ => { }, CancellationToken.None).ConfigureAwait(false);
            _ = _closed.Task.ContinueWith(static t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            _ = await Task.WhenAny(_closed.Task, Task.Delay(AckTimeout)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // 已断开或确认失败：直接走 Close 帧。
        }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // 已断开。
        }
    }

    /// <summary>
    /// 发送一条上行事件：动词键 <paramref name="verbKey"/> 默认 action（MOSS 实时接口实测），播放回执同键；+ <paramref name="writeBody"/> 写其余字段。Utf8JsonWriter 手工构造，不新建 DTO 与序列化上下文；发送经信号量串行化，避免帧交错。
    /// </summary>
    private async Task SendJsonAsync(string type, Action<Utf8JsonWriter> writeBody, CancellationToken cancellationToken, string verbKey = "action")
    {
        if (_socket.State != WebSocketState.Open) throw new InvalidOperationException("上游实时连接已断开");
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString(verbKey, type);
            writeBody(writer);
            writer.WriteEndObject();
        }
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(buffer.WrittenMemory, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
        }
        finally { _sendLock.Release(); }
    }

    /// <summary>
    /// 接收循环：拼完整消息 → 文本帧解 <c>type</c> 完成确认 TCS 并回调 <see cref="OnEvent"/>，二进制帧回调 <see cref="OnBinaryAudio"/>；异常与 EOF 回调 <see cref="OnDisconnected"/>。
    /// </summary>
    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        var message = new ArrayBufferWriter<byte>(16 * 1024);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                message.Clear();
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        FailPending("上游连接已关闭");
                        OnDisconnected?.Invoke("上游关闭连接");
                        return;
                    }
                    message.Write(buffer.AsSpan(0, result.Count));
                    if (message.WrittenCount > MaxMessageBytes)
                    {
                        FailPending("上游消息超限");
                        OnDisconnected?.Invoke("上游消息超限");
                        return;
                    }
                }
                while (!result.EndOfMessage);
                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    OnBinaryAudio?.Invoke(message.WrittenMemory);
                }
                else
                {
                    HandleTextMessage(message.WrittenMemory);
                }
            }
        }
        catch (OperationCanceledException) { FailPending("会话已结束"); } // Dispose 路径：只唤醒等待方，不回调断连。
        catch (WebSocketException)
        {
            FailPending("上游连接异常");
            OnDisconnected?.Invoke("上游连接异常");
        }
        catch (Exception)
        {
            // 未预期异常（如 JSON 类型误用）不应让接收循环静默终止：唤醒等待方并上报断连。
            FailPending("接收循环异常");
            OnDisconnected?.Invoke("接收循环异常");
        }
    }

    /// <summary>解析一条完整文本消息并分发；JSON 非法或无 action 字段的消息静默跳过（MOSS 下行动词键为 action）。</summary>
    private void HandleTextMessage(ReadOnlyMemory<byte> utf8)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8);
        }
        catch (JsonException) { return; } // 非 JSON 文本：不落日志（可能含敏感内容），直接丢弃。

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("action", out var typeProperty)
                || typeProperty.ValueKind != JsonValueKind.String)
            {
                return;
            }
            var eventType = typeProperty.GetString()!;
            root.TryGetProperty("data", out var data);
            switch (eventType)
            {
                case "session_attached":
                    if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("session_id", out var id)
                        && id.ValueKind == JsonValueKind.String)
                    {
                        SessionId = id.GetString();
                    }
                    _attached.TrySetResult();
                    break;
                case "session.updated":
                    if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("error", out var err)
                        && err.ValueKind is not JsonValueKind.Null
                        && !(err.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(err.GetString())))
                    {
                        var code = err.ValueKind == JsonValueKind.Object && err.TryGetProperty("code", out var c) ? c.ToString() : "unknown";
                        _updated.TrySetException(new InvalidOperationException("session.update 被拒绝，error.code=" + code));
                    }
                    else { _updated.TrySetResult(); }
                    break;
                case "voice_changed": _voiceChanged.TrySetResult(); break;
                case "conversation.item.created": _toolAck.TrySetResult(); break;
                case "session.closed": _closed.TrySetResult(); break;
                case "error":
                    // 上游拒绝会话时只回 error 事件；不处理会让调用方等满 5 秒超时且看不到原因。
                    var detail = data.ValueKind == JsonValueKind.Object ? data.GetRawText() : data.ToString();
                    _ = Console.Error.WriteLineAsync("上游 error 事件: " + TruncateForLog(detail));
                    FailPending("上游返回 error: " + TruncateForLog(detail));
                    break;
            }
            MapEvent(eventType, root);
            OnEvent?.Invoke(eventType, root);
        }
    }

    /// <summary>详细事件映射接缝：Events 批提供实现；本批仅声明（partial 无实现时调用被编译器移除）。</summary>
    partial void MapEvent(string eventType, JsonElement payload);

    /// <summary>日志用：截断到 300 字符并去掉换行，避免刷屏；不在此处脱敏，调用方按需处理。</summary>
    private static string TruncateForLog(string s)
    {
        s = (s ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
        return s.Length <= 300 ? s : s[..300];
    }

    /// <summary>断连 / 收尾时唤醒仍在等确认的调用方，避免等满超时。</summary>
    private void FailPending(string reason)
    {
        var error = new InvalidOperationException(reason);
        _attached.TrySetException(error);
        _updated.TrySetException(error);
        _voiceChanged.TrySetException(error);
        _toolAck.TrySetException(error);
        _closed.TrySetException(error);
    }

    /// <summary>释放：停接收循环、唤醒等待方、关套接字。幂等。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _lifetime.Cancel();
        FailPending("会话已结束");
        if (_receiveLoop is not null)
        {
            try { await _receiveLoop.ConfigureAwait(false); } // 循环内部已吞收尾异常。
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException) { /* 已释放 */ }
        }
        _socket.Dispose();
        _lifetime.Dispose();
        _sendLock.Dispose();
    }
}
