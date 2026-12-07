using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>
/// 与千问实时识别（Qwen-Audio-ASR-Message）的会话：<c>run-task</c> → 二进制 PCM → <c>finish-task</c>。
/// 只做「上行音频 → 上行转写文本」，服务端不返回音频。上行发送与下行解析分处两个文件，
/// 下行部分见 <c>QianwenAsrClient.Events.cs</c>。
/// </summary>
internal sealed partial class QianwenAsrClient : IAsyncDisposable
{
    /// <summary>握手（TCP + WebSocket + <c>task-started</c>）最长 8 s；任务启动要走模型调度。</summary>
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(8);

    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<QianwenEvent> _events = Channel.CreateUnbounded<QianwenEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>任务标识：随每条控制事件上送，服务端据此把事件归到同一次任务。</summary>
    private readonly string _taskId = Guid.NewGuid().ToString("N");

    private Task? _receiveLoop;
    private int _disposed;

    /// <summary>
    /// 是否已上报过「夹在 <c>result-generated</c> 里的错误」。上游会逐帧重复同一个原因，
    /// 只报第一次，避免把界面与日志刷满。见 <c>QianwenAsrClient.Events.cs</c> 的 <c>PublishInlineError</c>。
    /// </summary>
    private int _inlineErrorReported;

    /// <summary>会话内上游事件；连接断开后通道以 <see cref="QianwenEventKind.Disconnected"/> 收尾。</summary>
    public ChannelReader<QianwenEvent> Events => _events.Reader;

    /// <summary>
    /// 建连并下发 <c>run-task</c>，等到服务端 <c>task-started</c> 才返回。
    /// 任一步失败抛 <see cref="QianwenUpstreamException"/>，错误码按 03 §5.7 映射。
    /// </summary>
    /// <param name="hotwords">热词候选；空表示不上送 <c>vocabulary</c>。</param>
    public async Task ConnectAsync(
        QianwenConfig config,
        IReadOnlyList<string>? hotwords,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);

        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        handshake.CancelAfter(HandshakeTimeout);

        try
        {
            // API Key 只能放在握手请求头；浏览器无法设请求头的限制不适用于本进程。
            _socket.Options.SetRequestHeader("Authorization", "Bearer " + config.ApiKey);

            await _socket.ConnectAsync(config.BuildUri(), handshake.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new QianwenUpstreamException(SpeechErrorCode.UpstreamTimeout, "连接语音服务超时");
        }
        catch (WebSocketException ex)
        {
            throw Translate(ex);
        }

        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_lifetime.Token), CancellationToken.None);

        // 连接后第一条消息必须是 run-task，参数在 payload 里，模型 ID 也在其中（不拼查询串）。
        await SendJsonAsync("run-task", streaming: true, writer => WriteRunTask(writer, config, hotwords), handshake.Token)
            .ConfigureAwait(false);

        var finished = await Task.WhenAny(_started.Task, Task.Delay(HandshakeTimeout, handshake.Token))
            .ConfigureAwait(false);

        if (finished != _started.Task)
        {
            throw new QianwenUpstreamException(SpeechErrorCode.UpstreamTimeout, "语音服务未在时限内启动识别");
        }

        // task-started 之前失败时 _started 带的是异常，直接抛出映射后的错误。
        await _started.Task.ConfigureAwait(false);
    }

    /// <summary>上送一帧裸 PCM（16 kHz / 单声道 / S16LE，无 WAV 头、无前缀）。</summary>
    public async Task SendAudioAsync(ReadOnlyMemory<byte> pcm, CancellationToken cancellationToken)
    {
        if (_socket.State != WebSocketState.Open)
        {
            throw new QianwenUpstreamException(SpeechErrorCode.UpstreamClosed, "语音服务连接已断开");
        }

        await _socket.SendAsync(pcm, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 发出 <c>finish-task</c>：服务端把最后一句判完，随后下发 <c>task-finished</c>。
    /// 之后不再上送音频。
    /// </summary>
    public async Task FinishAsync(CancellationToken cancellationToken)
    {
        if (_socket.State != WebSocketState.Open)
        {
            return;
        }

        try
        {
            await SendJsonAsync("finish-task", streaming: false, static writer =>
            {
                writer.WriteStartObject("payload");
                writer.WriteStartObject("input");
                writer.WriteEndObject();
                writer.WriteEndObject();
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // 上游已断：终稿改由最后快照兜底。
        }
    }

    private static void WriteRunTask(Utf8JsonWriter writer, QianwenConfig config, IReadOnlyList<string>? hotwords)
    {
        writer.WriteStartObject("payload");
        writer.WriteString("task_group", "audio");
        writer.WriteString("task", "asr");
        writer.WriteString("function", "recognition");
        writer.WriteString("model", config.Model);

        writer.WriteStartObject("parameters");
        writer.WriteString("format", "pcm");
        writer.WriteNumber("sample_rate", SessionAudioDescriptor.SampleRateValue);
        writer.WriteNumber("max_sentence_silence", config.MaxSentenceSilenceMs);
        writer.WriteBoolean("disfluency_removal_enabled", config.DisfluencyRemoval);

        // intermediate_result_enabled 固定 true：manifest 声明 partial=snapshot，界面要边录边出字。
        writer.WriteBoolean("intermediate_result_enabled", true);

        if (config.HasLanguageHint)
        {
            writer.WriteString("language", config.Language);
        }

        WriteVocabulary(writer, hotwords);

        writer.WriteEndObject(); // parameters

        writer.WriteStartObject("input");
        writer.WriteEndObject();

        writer.WriteEndObject(); // payload
    }

    /// <summary>百炼 <c>vocabulary</c>：<c>{ "热词": 权重 }</c>。权重固定，不给用户多一个调不对的旋钮。</summary>
    private static void WriteVocabulary(Utf8JsonWriter writer, IReadOnlyList<string>? hotwords)
    {
        if (hotwords is not { Count: > 0 })
        {
            return;
        }

        var usable = hotwords.Where(word => !string.IsNullOrWhiteSpace(word)).ToArray();
        if (usable.Length == 0)
        {
            // 全是空白词：不上送空对象，行为与服务端「无热词」一致。
            return;
        }

        writer.WriteStartObject("vocabulary");
        foreach (var word in usable)
        {
            writer.WriteNumber(word.Trim(), QianwenConfig.HotwordWeight);
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// 发送一条控制事件：<c>header.action</c> + 与任务绑定的 <c>task_id</c>，
    /// <paramref name="writeBody"/> 负责写 <c>payload</c>。
    /// </summary>
    private async Task SendJsonAsync(
        string action,
        bool streaming,
        Action<Utf8JsonWriter> writeBody,
        CancellationToken cancellationToken)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            writer.WriteStartObject("header");
            writer.WriteString("action", action);
            writer.WriteString("task_id", _taskId);

            // streaming 只在 run-task 上声明；finish-task 重复带它没有语义收益。
            if (streaming)
            {
                writer.WriteString("streaming", "duplex");
            }

            writer.WriteEndObject();

            writeBody(writer);

            writer.WriteEndObject();
        }

        // 上行报文落 stderr：服务端只回一句 task-failed 时，没有请求内容无法定位是哪一步。
        if (UpstreamTrace.Enabled)
        {
            await Console.Error.WriteLineAsync(
                "qianwen-asr -> " + System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan)).ConfigureAwait(false);
        }

        await _socket.SendAsync(
            buffer.WrittenMemory,
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>握手失败时唤醒等待方，避免它等满超时。</summary>
    private void FailStart(QianwenUpstreamException error) => _started.TrySetException(error);

    /// <summary>优雅关闭：先发 Close 帧，超时直接中断。</summary>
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

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await _lifetime.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // 已释放。
        }

        FailStart(new QianwenUpstreamException(SpeechErrorCode.UpstreamClosed, "会话已结束"));

        if (_receiveLoop is not null)
        {
            try
            {
                await _receiveLoop.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
            {
                // 收尾路径。
            }
        }

        _socket.Dispose();
        _lifetime.Dispose();
    }
}
