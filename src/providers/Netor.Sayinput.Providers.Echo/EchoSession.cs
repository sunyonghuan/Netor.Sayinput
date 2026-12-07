using System.Text.Json;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.Echo;

/// <summary>
/// serve 模式的帧循环。读写各用一条独立任务，互不加锁（执行单 S5）。
/// 下行帧写完立即 Flush，否则对端会等到缓冲填满才看到数据。
/// </summary>
internal sealed class EchoSession : IAsyncDisposable
{
    private readonly Stream _output;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private int _unknownStreak;
    private string? _sessionId;
    private int _audioChunks;
    private int _segmentId;
    private bool _wroteAnyFrame;

    public EchoSession(Stream output) => _output = output;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        // 进程启动必须先发一条 ProcessState（03 §5.1）。
        await WriteProcessStateAsync(SpeechProcessStateKind.Ready, null, "echo 已就绪", cancellationToken)
            .ConfigureAwait(false);

        using var stdin = Console.OpenStandardInput();
        var header = new byte[SpeechFrameType.HeaderLength];

        while (!cancellationToken.IsCancellationRequested)
        {
            if (!await ReadExactlyAsync(stdin, header, cancellationToken).ConfigureAwait(false))
            {
                // 主进程关闭 stdin：完成收尾并退出（03 §2）。
                return;
            }

            if (!SpeechFrameCodec.TryReadHeader(header, out var type, out var length))
            {
                throw new SpeechProtocolException("帧头不完整");
            }

            var payload = length == 0 ? [] : new byte[length];
            if (length > 0 && !await ReadExactlyAsync(stdin, payload, cancellationToken).ConfigureAwait(false))
            {
                throw new SpeechProtocolException("载荷被截断");
            }

            await HandleFrameAsync(type, payload, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleFrameAsync(byte type, byte[] payload, CancellationToken cancellationToken)
    {
        if (!SpeechFrameType.IsKnown(type))
        {
            // 未知帧跳过载荷继续（03 §3 规则 2）；连续超限才判协议错。
            _unknownStreak++;
            await Console.Error.WriteLineAsync($"忽略未知帧 type=0x{type:X2}，连续 {_unknownStreak}").ConfigureAwait(false);

            if (_unknownStreak > SpeechFrameType.MaxConsecutiveUnknownFrames)
            {
                throw new SpeechProtocolException("连续未知帧超过上限");
            }

            return;
        }

        _unknownStreak = 0;

        switch (type)
        {
            case SpeechFrameType.Ping:
                await WriteEmptyAsync(SpeechFrameType.Pong, cancellationToken).ConfigureAwait(false);
                return;

            case SpeechFrameType.SessionStart:
                await OnSessionStartAsync(payload, cancellationToken).ConfigureAwait(false);
                return;

            case SpeechFrameType.AudioChunk:
                _audioChunks++;
                return;

            case SpeechFrameType.SessionEnd:
                await OnSessionEndAsync(cancellationToken).ConfigureAwait(false);
                return;

            case SpeechFrameType.Abort:
                await OnAbortAsync(cancellationToken).ConfigureAwait(false);
                return;

            default:
                // 下行帧出现在上行通道：方向位不符，属协议错误。
                throw new SpeechProtocolException($"收到反方向帧 type=0x{type:X2}");
        }
    }

    private async Task OnSessionStartAsync(byte[] payload, CancellationToken cancellationToken)
    {
        SessionStartPayload? start;
        try
        {
            start = JsonSerializer.Deserialize(payload, SpeechPayloadJsonContext.Default.SessionStartPayload);
        }
        catch (JsonException ex)
        {
            await WriteFailedAsync(1007, $"SessionStart 载荷无法解析：{ex.Message}", cancellationToken).ConfigureAwait(false);
            await WriteClosedAsync(SpeechCloseReason.Failed, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (start is null)
        {
            await WriteFailedAsync(1007, "SessionStart 载荷为空", cancellationToken).ConfigureAwait(false);
            await WriteClosedAsync(SpeechCloseReason.Failed, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (start.ProtocolVersion != SpeechFrameType.ProtocolVersion)
        {
            await WriteFailedAsync(1005, "协议版本不匹配", cancellationToken).ConfigureAwait(false);
            await WriteClosedAsync(SpeechCloseReason.Failed, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!start.Audio.IsSupported)
        {
            await WriteFailedAsync(1006, "不支持的音频格式", cancellationToken).ConfigureAwait(false);
            await WriteClosedAsync(SpeechCloseReason.Failed, cancellationToken).ConfigureAwait(false);
            return;
        }

        _sessionId = start.SessionId;
        _audioChunks = 0;
        _segmentId = 0;

        var ready = new ReadyPayload { SessionId = start.SessionId, Upstream = "ready", Engine = "echo" };
        await WriteJsonAsync(SpeechFrameType.Ready, ready, SpeechPayloadJsonContext.Default.ReadyPayload, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>echo 的「转写」：把收到的音频字节数当作文本回显，证明帧层通了。</summary>
    private async Task OnSessionEndAsync(CancellationToken cancellationToken)
    {
        if (_sessionId is null)
        {
            await WriteClosedAsync(SpeechCloseReason.Aborted, cancellationToken).ConfigureAwait(false);
            return;
        }

        var bytes = _audioChunks * SpeechFrameType.AudioChunkBytes;
        var text = $"echo {_audioChunks} frames / {bytes} bytes";

        var partial = new PartialPayload
        {
            SessionId = _sessionId,
            SegmentId = _segmentId,
            Seq = 0,
            Text = text,
        };
        await WriteJsonAsync(SpeechFrameType.Partial, partial, SpeechPayloadJsonContext.Default.PartialPayload, cancellationToken)
            .ConfigureAwait(false);

        var final = new FinalPayload
        {
            SessionId = _sessionId,
            SegmentId = _segmentId,
            Seq = 0,
            Text = text,
        };
        await WriteJsonAsync(SpeechFrameType.Final, final, SpeechPayloadJsonContext.Default.FinalPayload, cancellationToken)
            .ConfigureAwait(false);

        await WriteClosedAsync(SpeechCloseReason.Completed, cancellationToken).ConfigureAwait(false);
        _sessionId = null;
    }

    private async Task OnAbortAsync(CancellationToken cancellationToken)
    {
        await WriteClosedAsync(SpeechCloseReason.Aborted, cancellationToken).ConfigureAwait(false);
        _sessionId = null;
    }

    private Task WriteProcessStateAsync(string state, int? progress, string? message, CancellationToken ct)
    {
        var payload = new ProcessStatePayload { State = state, Progress = progress, Message = message };
        return WriteJsonAsync(SpeechFrameType.ProcessState, payload, SpeechPayloadJsonContext.Default.ProcessStatePayload, ct);
    }

    private Task WriteFailedAsync(int code, string message, CancellationToken ct)
    {
        var payload = new FailedPayload
        {
            Code = code,
            Message = message,
            Recoverable = SpeechErrorCode.IsRecoverable(code),
            SessionId = _sessionId,
        };
        return WriteJsonAsync(SpeechFrameType.Failed, payload, SpeechPayloadJsonContext.Default.FailedPayload, ct);
    }

    private Task WriteClosedAsync(string reason, CancellationToken ct)
    {
        var payload = new ClosedPayload
        {
            SessionId = _sessionId ?? string.Empty,
            Reason = reason,
            AudioChunks = _audioChunks,
            AudioDropped = 0,
        };
        return WriteJsonAsync(SpeechFrameType.Closed, payload, SpeechPayloadJsonContext.Default.ClosedPayload, ct);
    }

    private Task WriteJsonAsync<T>(
        byte type,
        T value,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo,
        CancellationToken ct)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        return WriteFrameAsync(type, payload, ct);
    }

    private async Task WriteFrameAsync(byte type, byte[] payload, CancellationToken ct)
    {
        var frame = SpeechFrameCodec.Encode(type, payload);

        // 写侧串行化：即使只有一个写者，SemaphoreSlim 也让「写完即 Flush」在语义上原子。
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(frame, ct).ConfigureAwait(false);
            await _output.FlushAsync(ct).ConfigureAwait(false);
            _wroteAnyFrame = true;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private Task WriteEmptyAsync(byte type, CancellationToken ct) => WriteFrameAsync(type, [], ct);

    /// <summary>循环读取直到填满缓冲；返回 false 表示流已结束。</summary>
    private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (_wroteAnyFrame)
        {
            await _output.FlushAsync().ConfigureAwait(false);
        }

        _writeLock.Dispose();
    }
}
