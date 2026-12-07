using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>
/// 下行帧写出口（03 §4.2）。所有下行帧集中在这里写出，写侧串行化并每帧立即 flush
/// （03 §9 硬性约定 3）。serve 模式 stdout 只允许二进制帧，日志一律 stderr。
/// </summary>
internal sealed class QianwenFrameWriter : IAsyncDisposable
{
    private readonly Stream _output;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private string _sessionId = string.Empty;
    private int _audioChunks;
    private int _audioDropped;
    private int _disposed;

    public QianwenFrameWriter(Stream output) => _output = output;

    /// <summary>当前会话 id；无会话时为空串。</summary>
    public string SessionId => _sessionId;

    public void BeginSession(string sessionId)
    {
        _sessionId = sessionId;
        _audioChunks = 0;
        _audioDropped = 0;
    }

    public void EndSession() => _sessionId = string.Empty;

    public void CountAudio() => _audioChunks++;

    public void CountDropped() => _audioDropped++;

    public Task WriteProcessStateAsync(string state, int? progress, string? message, CancellationToken ct)
    {
        var payload = new ProcessStatePayload { State = state, Progress = progress, Message = message };
        return WriteJsonAsync(
            SpeechFrameType.ProcessState,
            payload,
            SpeechPayloadJsonContext.Default.ProcessStatePayload,
            ct);
    }

    /// <summary>会话已与上游握手成功；<c>engine</c> 填实际模型 ID，便于界面与日志核对。</summary>
    public Task WriteReadyAsync(string sessionId, string engine, CancellationToken ct)
    {
        var payload = new ReadyPayload { SessionId = sessionId, Upstream = "ready", Engine = engine };
        return WriteJsonAsync(SpeechFrameType.Ready, payload, SpeechPayloadJsonContext.Default.ReadyPayload, ct);
    }

    public Task WritePartialAsync(int segmentId, int seq, string text, CancellationToken ct)
    {
        var payload = new PartialPayload
        {
            SessionId = _sessionId,
            SegmentId = segmentId,
            Seq = seq,
            Text = text,
        };
        return WriteJsonAsync(SpeechFrameType.Partial, payload, SpeechPayloadJsonContext.Default.PartialPayload, ct);
    }

    public Task WriteFinalAsync(int segmentId, int seq, string text, CancellationToken ct)
    {
        var payload = new FinalPayload
        {
            SessionId = _sessionId,
            SegmentId = segmentId,
            Seq = seq,
            Text = text,
        };
        return WriteJsonAsync(SpeechFrameType.Final, payload, SpeechPayloadJsonContext.Default.FinalPayload, ct);
    }

    public Task WriteFailedAsync(int code, string message, CancellationToken ct)
    {
        var payload = new FailedPayload
        {
            Code = code,
            Message = message,
            Recoverable = SpeechErrorCode.IsRecoverable(code),
            SessionId = string.IsNullOrEmpty(_sessionId) ? null : _sessionId,
        };
        return WriteJsonAsync(SpeechFrameType.Failed, payload, SpeechPayloadJsonContext.Default.FailedPayload, ct);
    }

    public Task WriteClosedAsync(string reason, CancellationToken ct)
    {
        var payload = new ClosedPayload
        {
            SessionId = _sessionId,
            Reason = reason,
            AudioChunks = _audioChunks,
            AudioDropped = _audioDropped,
        };
        return WriteJsonAsync(SpeechFrameType.Closed, payload, SpeechPayloadJsonContext.Default.ClosedPayload, ct);
    }

    public Task WritePongAsync(CancellationToken ct) => WriteFrameAsync(SpeechFrameType.Pong, [], ct);

    private Task WriteJsonAsync<T>(byte type, T value, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        return WriteFrameAsync(type, payload, ct);
    }

    private async Task WriteFrameAsync(byte type, byte[] payload, CancellationToken ct)
    {
        var frame = SpeechFrameCodec.Encode(type, payload);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(frame, ct).ConfigureAwait(false);
            await _output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// 幂等释放：帧循环与配置不可用两条路径都可能走到这里，重复调用不得抛异常。
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _output.FlushAsync().ConfigureAwait(false);
        }
        catch (IOException)
        {
            // 主进程已关闭管道。
        }
        finally
        {
            _lock.Release();
        }

        _lock.Dispose();
    }
}
