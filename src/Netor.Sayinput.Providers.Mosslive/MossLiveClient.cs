using System.Buffers;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.Mosslive;

/// <summary>
/// 与 MOSS-Live 的实时会话（<c>wss://api.mosi.cn/v1/realtime</c>）。
/// 只做「上行音频 → 上行转写文本」，服务端下发的语音与模型回答全部忽略。
/// 上行发送与下行事件解析分处两个文件，事件解析见 <c>MossLiveClient.Events.cs</c>。
/// </summary>
internal sealed partial class MossLiveClient : IAsyncDisposable
{
    /// <summary>按会话建连，Ready 最长允许 5 s（03 §5.4）。</summary>
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);

    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<MossEvent> _events = Channel.CreateUnbounded<MossEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private readonly TaskCompletionSource _attached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _configured = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _receiveLoop;
    private int _disposed;

    /// <summary>会话内上游事件；连接断开后通道以 <see cref="MossEventKind.Disconnected"/> 收尾。</summary>
    public ChannelReader<MossEvent> Events => _events.Reader;

    /// <summary>
    /// 建连并完成配置：<c>attach_session</c> → <c>session.update</c> → <c>media.configure</c> → <c>mic_state</c>。
    /// 任一步失败抛 <see cref="MossUpstreamException"/>，错误码按 03 §5.7 映射。
    /// </summary>
    public async Task ConnectAsync(MossConfig config, CancellationToken cancellationToken)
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
            throw new MossUpstreamException(SpeechErrorCode.UpstreamTimeout, "连接语音服务超时");
        }
        catch (WebSocketException ex)
        {
            throw Translate(ex);
        }

        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_lifetime.Token), CancellationToken.None);

        // 1. 连接后的第一条消息必须是 attach_session，否则服务端以 1008 关闭。
        await SendJsonAsync(writer => writer.WriteString("action", "attach_session"), handshake.Token)
            .ConfigureAwait(false);
        await AwaitAsync(_attached.Task, "建立会话超时").ConfigureAwait(false);

        // 2. 会话指令：压制模型作答，只要转写。写入失败不阻断主流程（仍能拿快照）。
        await SendJsonAsync(writer =>
        {
            writer.WriteString("action", "session.update");
            writer.WriteStartObject("session");
            writer.WriteString("instructions", config.Instructions);
            writer.WriteEndObject();
        }, handshake.Token).ConfigureAwait(false);
        await AwaitAsync(_configured.Task, "会话配置超时").ConfigureAwait(false);

        // 3. 显式声明上行 pcm16 / 16 kHz，并让服务端代为确认播放回执。
        //    下行音频本进程不解码，若保持默认 playback=client 会因缺回执阻塞后续回合。
        await SendJsonAsync(writer =>
        {
            writer.WriteString("action", "media.configure");

            writer.WriteStartObject("input_audio");
            writer.WriteString("format", "pcm16");
            writer.WriteNumber("sample_rate", 16000);
            writer.WriteEndObject();

            writer.WriteString("playback", "server");
        }, cancellationToken).ConfigureAwait(false);

        // 4. 开启麦克风输入。
        await SendJsonAsync(writer =>
        {
            writer.WriteString("action", "mic_state");
            writer.WriteBoolean("enabled", true);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>上送一帧裸 PCM（16 kHz / 单声道 / S16LE，无 WAV 头、无前缀）。</summary>
    public async Task SendAudioAsync(ReadOnlyMemory<byte> pcm, CancellationToken cancellationToken) =>
        await _socket.SendAsync(pcm, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken)
            .ConfigureAwait(false);

    /// <summary>关闭麦克风，促使服务端把当前一轮判为结束并给出终稿。</summary>
    public async Task EndInputAsync(CancellationToken cancellationToken)
    {
        if (_socket.State != WebSocketState.Open)
        {
            return;
        }

        try
        {
            await SendJsonAsync(writer =>
            {
                writer.WriteString("action", "mic_state");
                writer.WriteBoolean("enabled", false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // 上游已断：终稿改由最后快照兜底。
        }
    }

    /// <summary>等待握手某一步完成；超时统一转成 <see cref="MossUpstreamException"/>。</summary>
    private static async Task AwaitAsync(Task task, string timeoutMessage)
    {
        var finished = await Task.WhenAny(task, Task.Delay(HandshakeTimeout)).ConfigureAwait(false);

        if (finished != task)
        {
            throw new MossUpstreamException(SpeechErrorCode.UpstreamTimeout, timeoutMessage);
        }

        await task.ConfigureAwait(false);
    }

    private async Task SendJsonAsync(Action<Utf8JsonWriter> write, CancellationToken cancellationToken)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        // 上行 JSON 落 stderr：服务端只回一句 invalid control event 时，没有请求内容无法定位是哪一步。
        if (UpstreamTrace.Enabled)
        {
            await Console.Error.WriteLineAsync("mosslive -> " + System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan))
                .ConfigureAwait(false);
        }

        await _socket.SendAsync(
            buffer.WrittenMemory,
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>握手失败时唤醒所有等待方，避免它们各自等满超时。</summary>
    private void CompleteAll(Exception error)
    {
        _attached.TrySetException(error);
        _configured.TrySetException(error);
    }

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

        CompleteAll(new MossUpstreamException(SpeechErrorCode.UpstreamClosed, "会话已结束"));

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
