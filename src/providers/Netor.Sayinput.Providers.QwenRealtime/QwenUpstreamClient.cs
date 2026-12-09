using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// 上游连接配置快照（endpoint / apiKey / model / voiceId / instructions）。
/// 与 <c>RealtimeSession</c> 的私有嵌套 ProviderConfig 同构；因其为 private 无法跨文件复用，
/// 且本批不改骨架文件，故在此独立定义。apiKey 只进握手请求头，不得出现在日志与异常消息。
/// </summary>
internal sealed record QwenConfig(
    string? Endpoint,
    string? ApiKey,
    string? Model,
    string? VoiceId,
    string? Instructions)
{
    /// <summary>千问 realtime 默认端点；config.endpoint 可覆盖基址，model 始终拼查询串。</summary>
    public const string DefaultEndpoint = "wss://maas.qianwenaiapi.com/api-ws/v1/realtime";

    /// <summary>构造握手 URI：基址 + model 查询参数（值经 URL 转义）；调用前须保证 Model 非空。</summary>
    public Uri BuildUri()
    {
        var baseUri = string.IsNullOrWhiteSpace(Endpoint) ? DefaultEndpoint : Endpoint.Trim();
        var separator = baseUri.Contains('?') ? '&' : '?';
        return new Uri(baseUri + separator + "model=" + Uri.EscapeDataString(Model!));
    }
}

/// <summary>
/// 千问 realtime 上游 WebSocket 客户端（a-2a 主体）：建连鉴权 → <c>session.created</c> →
/// <c>session.update</c> / <c>session.updated</c> 就绪，上行音频 Base64 走
/// <c>input_audio_buffer.append</c>，取消走 <c>response.cancel</c>，工具结果走
/// <c>conversation.item.create(function_call_output)</c>。
/// 本批接收循环只做最小分发（完成握手 TCS + 回调 <see cref="OnEvent"/>），
/// 详细事件到 realtime 下行帧的映射由 <c>QwenUpstreamClient.Events.cs</c>（Events 批）实现。
/// </summary>
internal sealed partial class QwenUpstreamClient : IAsyncDisposable
{
    /// <summary>建连与握手确认（session.created / session.updated）各限时 5 s。</summary>
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>单条下行文本消息上限 4 MiB：超限视为异常连接，防失控分配。</summary>
    private const int MaxMessageBytes = 4 * 1024 * 1024;

    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private readonly TaskCompletionSource _created = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _updated = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task? _receiveLoop;
    private int _disposed;

    /// <summary>上游会话标识：来自 <c>session.created</c> 的 <c>session.id</c>；未建连时为 null。</summary>
    internal string? SessionId { get; private set; }

    /// <summary>
    /// 事件出口：接收循环解析出 <c>type</c> 后同步回调（eventType, 完整事件 JSON）。
    /// payload 依附于本次解析的 JsonDocument，回调内须同步消费或 <c>Clone()</c>，不得留存引用。
    /// </summary>
    internal Action<string, JsonElement>? OnEvent { get; set; }

    /// <summary>断连出口：WebSocketException / 服务端 Close / 消息超限时回调一次，参数为脱敏原因。</summary>
    internal Action<string>? OnDisconnected { get; set; }

    /// <summary>
    /// 建连并等待 <c>session.created</c>。任一步失败抛 <see cref="InvalidOperationException"/>，
    /// 消息不含 apiKey 等凭据；调用方取消时抛 <see cref="OperationCanceledException"/>。
    /// </summary>
    public async Task ConnectAsync(QwenConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(config.ApiKey) || string.IsNullOrWhiteSpace(config.Model))
        {
            throw new InvalidOperationException("上游配置缺少 apiKey 或 model");
        }

        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        handshake.CancelAfter(HandshakeTimeout);

        try
        {
            // API Key 只放握手请求头；异常消息统一改写，避免携带请求细节。
            _socket.Options.SetRequestHeader("Authorization", "Bearer " + config.ApiKey);
            await _socket.ConnectAsync(config.BuildUri(), handshake.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("连接上游实时服务超时");
        }
        catch (WebSocketException)
        {
            throw new InvalidOperationException("连接上游实时服务失败");
        }

        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_lifetime.Token), CancellationToken.None);

        var finished = await Task.WhenAny(_created.Task, Task.Delay(HandshakeTimeout, handshake.Token))
            .ConfigureAwait(false);
        if (finished != _created.Task)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("上游未在时限内返回 session.created");
        }

        // 建连后断连时 _created 带的是异常，直接抛出。
        await _created.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// 下发 <c>session.update</c>（voice / instructions / tools / turn_detection），
    /// 等到 <c>session.updated</c> 才返回。tools 为 SessionOpen.tools 透传的
    /// <c>{name, description, parameters}</c> 数组，每项包装为
    /// <c>{type:"function", function:{...}}</c>；parameters 原样写入不改 Schema。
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
                    writer.WriteStartObject("function");
                    writer.WriteString("name", tool.GetProperty("name").GetString());
                    writer.WriteString("description", tool.GetProperty("description").GetString());
                    writer.WritePropertyName("parameters");
                    tool.GetProperty("parameters").WriteTo(writer);
                    writer.WriteEndObject(); // function
                    writer.WriteEndObject(); // tool
                }
            }

            writer.WriteEndArray();

            // 服务端 VAD 判停：切句归上游，本进程只上行音频。
            writer.WriteStartObject("turn_detection");
            writer.WriteString("type", "server_vad");
            writer.WriteEndObject();

            writer.WriteEndObject(); // session
        }, cancellationToken).ConfigureAwait(false);

        var finished = await Task.WhenAny(_updated.Task, Task.Delay(HandshakeTimeout, cancellationToken))
            .ConfigureAwait(false);
        if (finished != _updated.Task)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("上游未在时限内确认 session.updated");
        }

        await _updated.Task.ConfigureAwait(false);
    }

    /// <summary>上送一帧 PCM16 / 16 kHz / 单声道裸音频：Base64 编码走 <c>input_audio_buffer.append</c>。</summary>
    public Task SendAudioAsync(ReadOnlyMemory<byte> pcm16, CancellationToken cancellationToken)
    {
        var audio = Convert.ToBase64String(pcm16.Span);
        return SendJsonAsync("input_audio_buffer.append",
            writer => writer.WriteString("audio", audio), cancellationToken);
    }

    /// <summary>显式取消当前回复：<c>response.cancel</c>；打断回显由 Events 批按下行事件翻译。</summary>
    public Task SendCancelAsync(CancellationToken cancellationToken) =>
        SendJsonAsync("response.cancel", static _ => { }, cancellationToken);

    /// <summary>
    /// 注入一条用户文本消息（CLI 试会话触发用）：<c>conversation.item.create</c>，item 为
    /// <c>{type:"message", role:"user", content:[{type:"input_text", text}]}</c>。
    /// 1c 实测合成正弦音频不触发千问 server_vad，需配合 <see cref="SendResponseCreateAsync"/>
    /// 显式请求一轮回复。
    /// </summary>
    public Task SendTextItemAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);

        return SendJsonAsync("conversation.item.create", writer =>
        {
            writer.WriteStartObject("item");
            writer.WriteString("type", "message");
            writer.WriteString("role", "user");
            writer.WriteStartArray("content");
            writer.WriteStartObject();
            writer.WriteString("type", "input_text");
            writer.WriteString("text", text);
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject(); // item
        }, cancellationToken);
    }

    /// <summary>
    /// 显式请求上游生成一轮回复（CLI 试会话触发用）：<c>response.create</c>，无附加字段。
    /// 与 <see cref="SendTextItemAsync"/> 配对使用，保证文本注入后必定产生一轮完整回复。
    /// </summary>
    public Task SendResponseCreateAsync(CancellationToken cancellationToken) =>
        SendJsonAsync("response.create", static _ => { }, cancellationToken);

    /// <summary>
    /// 回送工具结果：<c>conversation.item.create</c>，item 为
    /// <c>{type:"function_call_output", call_id, output}</c>，output 是 JSON 字符串。
    /// 千问无逐项 ACK，发送成功即视为确认。
    /// </summary>
    public Task SendToolOutputAsync(string callId, string outputJson, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(callId);
        ArgumentNullException.ThrowIfNull(outputJson);

        return SendJsonAsync("conversation.item.create", writer =>
        {
            writer.WriteStartObject("item");
            writer.WriteString("type", "function_call_output");
            writer.WriteString("call_id", callId);
            writer.WriteString("output", outputJson);
            writer.WriteEndObject();
        }, cancellationToken);
    }

    /// <summary>优雅关闭：发 Close 帧（CloseOutputAsync），300 ms 内未完成即放弃，由 Dispose 收尾。</summary>
    public async Task CloseAsync()
    {
        if (_socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived))
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // 已断开。
        }
    }

    /// <summary>
    /// 发送一条上行事件：<c>type</c> + <paramref name="writeBody"/> 写其余字段。
    /// Utf8JsonWriter 手工构造，不新建 DTO 与序列化上下文；发送经信号量串行化，避免帧交错。
    /// </summary>
    private async Task SendJsonAsync(string type, Action<Utf8JsonWriter> writeBody, CancellationToken cancellationToken)
    {
        if (_socket.State != WebSocketState.Open)
        {
            throw new InvalidOperationException("上游实时连接已断开");
        }

        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", type);
            writeBody(writer);
            writer.WriteEndObject();
        }

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(buffer.WrittenMemory, WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>
    /// 接收循环最小版（本批）：拼完整文本消息 → 解析 <c>type</c> →
    /// <c>session.created</c> / <c>session.updated</c> 完成对应 TCS → 全部事件回调 <see cref="OnEvent"/>。
    /// 二进制帧忽略（千问下行音频在 JSON delta 内）；异常与 EOF 回调 <see cref="OnDisconnected"/>。
    /// 详细事件映射由 Events 批经 <see cref="MapEvent"/> 接入。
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

                    if (result.MessageType == WebSocketMessageType.Binary)
                    {
                        continue; // 千问下行音频在 JSON delta 内，二进制帧本批忽略。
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

                HandleTextMessage(message.WrittenMemory);
            }
        }
        catch (OperationCanceledException)
        {
            FailPending("会话已结束"); // Dispose 路径：只唤醒等待方，不回调断连。
        }
        catch (WebSocketException)
        {
            FailPending("上游连接异常");
            OnDisconnected?.Invoke("上游连接异常");
        }
    }

    /// <summary>解析一条完整文本消息并分发；JSON 非法或无 type 字段的消息静默跳过。</summary>
    private void HandleTextMessage(ReadOnlyMemory<byte> utf8)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8);
        }
        catch (JsonException)
        {
            return; // 非 JSON 文本：不落日志（可能含敏感内容），直接丢弃。
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var typeProperty)
                || typeProperty.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var eventType = typeProperty.GetString()!;
            switch (eventType)
            {
                case "session.created":
                    if (root.TryGetProperty("session", out var session)
                        && session.ValueKind == JsonValueKind.Object
                        && session.TryGetProperty("id", out var id)
                        && id.ValueKind == JsonValueKind.String)
                    {
                        SessionId = id.GetString();
                    }

                    _created.TrySetResult();
                    break;

                case "session.updated":
                    _updated.TrySetResult();
                    break;
            }

            MapEvent(eventType, root);
            OnEvent?.Invoke(eventType, root);
        }
    }

    /// <summary>
    /// 详细事件映射接缝：Events 批在 <c>QwenUpstreamClient.Events.cs</c> 提供实现，
    /// 把千问下行事件翻译为 realtime 下行帧。本批仅声明（partial 无实现时调用被编译器移除）。
    /// </summary>
    partial void MapEvent(string eventType, JsonElement payload);

    /// <summary>断连 / 收尾时唤醒仍在等握手确认的调用方，避免等满超时。</summary>
    private void FailPending(string reason)
    {
        var error = new InvalidOperationException(reason);
        _created.TrySetException(error);
        _updated.TrySetException(error);
    }

    /// <summary>释放：停接收循环、唤醒等待方、关套接字。幂等。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _lifetime.Cancel();

        FailPending("会话已结束");

        if (_receiveLoop is not null)
        {
            try
            {
                await _receiveLoop.ConfigureAwait(false); // 循环内部已吞收尾异常。
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
            {
                // 收尾路径：已释放。
            }
        }

        _socket.Dispose();
        _lifetime.Dispose();
        _sendLock.Dispose();
    }
}