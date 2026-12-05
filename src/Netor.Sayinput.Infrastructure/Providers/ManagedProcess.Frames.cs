using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// <see cref="ManagedProcess"/> 的帧协议部分（03 §3）：下行解帧与事件分发、上行组帧写入。
/// 5 字节头（type 1 字节 + length UInt32 小端，仅载荷），载荷上限 1 MiB。
/// </summary>
internal sealed partial class ManagedProcess
{
    private const int MaxConsecutiveUnknownFrames = SpeechFrameType.MaxConsecutiveUnknownFrames;

    /// <summary>
    /// 常驻下行读取循环：解帧 → 分发事件。子进程退出、<c>Closed</c> 后不结束，
    /// 只在新会话开始时清空上一会话遗留事件。只有本循环写 <paramref name="writer"/>。
    /// </summary>
    public async Task ReadLoopAsync(
        ChannelWriter<SpeechStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        var header = new byte[SpeechFrameType.HeaderLength];
        var unknownStreak = 0;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!await ReadExactlyAsync(_stdout, header, cancellationToken).ConfigureAwait(false))
                {
                    await writer.WriteAsync(
                        new SpeechStreamEvent.Closed(SpeechCloseReason.Failed, 0, 0),
                        cancellationToken).ConfigureAwait(false);
                    return;
                }

                var type = header[0];
                var length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1));

                if (length > SpeechFrameType.MaxFrameLength)
                {
                    _logger.LogError(
                        "供应商 {Id} 帧载荷超限 {Length}，终止通道",
                        _provider.Id,
                        length);
                    State = ProcessState.Failed;
                    StatusMessage = "子进程输出协议错误";
                    await writer.WriteAsync(
                        new SpeechStreamEvent.Closed(SpeechCloseReason.Failed, 0, 0),
                        cancellationToken).ConfigureAwait(false);
                    return;
                }

                var payload = length == 0 ? [] : new byte[length];
                if (length > 0 && !await ReadExactlyAsync(_stdout, payload, cancellationToken).ConfigureAwait(false))
                {
                    await writer.WriteAsync(
                        new SpeechStreamEvent.Closed(SpeechCloseReason.Failed, 0, 0),
                        cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (!SpeechFrameType.IsKnown(type))
                {
                    unknownStreak++;
                    if (unknownStreak > MaxConsecutiveUnknownFrames)
                    {
                        State = ProcessState.Failed;
                        StatusMessage = "子进程连续输出未知帧";
                        await writer.WriteAsync(
                            new SpeechStreamEvent.Closed(SpeechCloseReason.Failed, 0, 0),
                            cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    continue;
                }

                unknownStreak = 0;

                if (!SpeechFrameType.IsDownlink(type))
                {
                    // 上行帧出现在 stdout：方向位不符，协议错误。
                    State = ProcessState.Failed;
                    StatusMessage = "子进程输出了上行帧";
                    await writer.WriteAsync(
                        new SpeechStreamEvent.Closed(SpeechCloseReason.Failed, 0, 0),
                        cancellationToken).ConfigureAwait(false);
                    return;
                }

                await DispatchAsync(type, payload, writer, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消，不视为失败。
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "供应商 {Id} 的 stdout 读取中断", _provider.Id);
            State = ProcessState.Failed;
            StatusMessage = "子进程通道中断";
        }
        finally
        {
            writer.TryComplete();

            // 通道关闭时唤醒可能仍在等 ready 的启动方（子进程提前退出）。
            _ready.TrySetException(
                new SpeechStreamStartException(
                    "供应商 " + _provider.Id + " 在就绪前退出：" + (StatusMessage ?? "子进程通道已关闭")));
        }
    }

    /// <summary>
    /// 处理一帧。**任何单帧都不得结束读循环**：<c>Closed</c> 只表示本会话结束，
    /// 子进程紧接着就能服务下一会话。以前这里收到 <c>Closed</c> 就 <c>return</c>，
    /// <c>finally</c> 顺手 <c>TryComplete()</c> 关掉常驻下行通道，于是第二次会话
    /// <c>WaitToReadAsync</c> 立即返回 false、一个事件都拿不到，转写被静默判成
    /// <c>NoSpeech</c>——第一次说话正常、之后每句都说「没听清」。
    /// 读循环只在 stdout 断开、协议错误或取消时才退出。
    /// </summary>
    private async Task DispatchAsync(
        byte type,
        byte[] payload,
        ChannelWriter<SpeechStreamEvent> writer,
        CancellationToken cancellationToken)
    {
        switch (type)
        {
            case SpeechFrameType.ProcessState:
            {
                var state = TryDeserialize(payload, SpeechPayloadJsonContext.Default.ProcessStatePayload);
                if (state is not null)
                {
                    ApplyState(state);
                }

                return;
            }

            case SpeechFrameType.Pong:
                // 心跳应答，不进事件流。
                return;

            case SpeechFrameType.Ready:
                State = ProcessState.Ready;
                return;

            case SpeechFrameType.Partial:
            {
                var partial = TryDeserialize(payload, SpeechPayloadJsonContext.Default.PartialPayload);
                if (partial is not null && IsCurrentSession(partial.SessionId))
                {
                    await writer.WriteAsync(
                        new SpeechStreamEvent.Partial(partial.SegmentId, partial.Seq, partial.Text),
                        cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            case SpeechFrameType.Final:
            {
                var final = TryDeserialize(payload, SpeechPayloadJsonContext.Default.FinalPayload);
                if (final is not null && IsCurrentSession(final.SessionId))
                {
                    await writer.WriteAsync(
                        new SpeechStreamEvent.Final(final.SegmentId, final.Seq, final.Text, final.Confidence),
                        cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            case SpeechFrameType.Failed:
            {
                var failed = TryDeserialize(payload, SpeechPayloadJsonContext.Default.FailedPayload);
                if (failed is not null && IsCurrentSession(failed.SessionId))
                {
                    await writer.WriteAsync(
                        new SpeechStreamEvent.Failed(failed.Code, failed.Message, failed.Recoverable),
                        cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            case SpeechFrameType.Closed:
            {
                var closed = TryDeserialize(payload, SpeechPayloadJsonContext.Default.ClosedPayload)
                    ?? new ClosedPayload { SessionId = CurrentSessionId ?? string.Empty, Reason = SpeechCloseReason.Failed };

                // 上一会话的 Closed 迟到时不能当成本会话的终态：上一次可能因取消提前 yield break，
                // 残留的 Closed 会把这次会话直接截断成空结果。
                if (!IsCurrentSession(closed.SessionId))
                {
                    return;
                }

                await writer.WriteAsync(
                    new SpeechStreamEvent.Closed(closed.Reason, closed.AudioChunks, closed.AudioDropped),
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            default:
                return;
        }
    }

    /// <summary>
    /// 该帧是否属于当前会话。两侧任一缺 <c>sessionId</c> 时放行：老供应商或错误帧
    /// 可能不带该字段，此时按「无法判定」处理，宁可多收也不要误丢本会话的终稿。
    /// </summary>
    private bool IsCurrentSession(string? sessionId) =>
        string.IsNullOrEmpty(sessionId)
        || string.IsNullOrEmpty(CurrentSessionId)
        || string.Equals(sessionId, CurrentSessionId, StringComparison.Ordinal);

    private void ApplyState(ProcessStatePayload state)
    {
        StatusMessage = state.Message;

        State = state.State switch
        {
            SpeechProcessStateKind.Warming => ProcessState.Warming,
            SpeechProcessStateKind.Ready => ProcessState.Ready,
            SpeechProcessStateKind.Unavailable => ProcessState.Unavailable,
            _ => State,
        };

        if (state.State == SpeechProcessStateKind.Unavailable)
        {
            _logger.LogWarning("供应商 {Id} 报告不可用：{Message}", _provider.Id, state.Message);
            _ready.TrySetException(
                new SpeechStreamStartException(
                    "供应商 " + _provider.Id + " 不可用：" + (state.Message ?? "未给出原因")));
            return;
        }

        if (State == ProcessState.Ready)
        {
            _ready.TrySetResult();
        }
    }

    /// <summary>
    /// 上行写入循环：<c>SessionStart</c> → 音频帧 → <c>SessionEnd</c>。
    /// 音频帧写失败或积压不阻塞采集：调用方已用有界通道限流。
    /// </summary>
    public async Task WriteLoopAsync(
        SpeechSessionOptions options,
        string sessionId,
        IAsyncEnumerable<ReadOnlyMemory<byte>> audio,
        CancellationToken cancellationToken)
    {
        try
        {
            var start = new SessionStartPayload
            {
                SessionId = sessionId,
                Audio = SessionAudioDescriptor.MainProcess,
                Language = options.Language,
                Hotwords = options.Hotwords,
                Persona = options.Persona,
            };

            await WriteJsonAsync(SpeechFrameType.SessionStart, start, SpeechPayloadJsonContext.Default.SessionStartPayload, cancellationToken)
                .ConfigureAwait(false);

            await foreach (var chunk in audio.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                await WriteFrameAsync(SpeechFrameType.AudioChunk, chunk, cancellationToken).ConfigureAwait(false);
            }

            await WriteFrameAsync(SpeechFrameType.SessionEnd, ReadOnlyMemory<byte>.Empty, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消路径：尽力发 Abort，不等待结果。
            await TryWriteAbortAsync().ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "供应商 {Id} 的 stdin 写入失败", _provider.Id);
        }
    }

    private async Task TryWriteAbortAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
            await WriteFrameAsync(SpeechFrameType.Abort, ReadOnlyMemory<byte>.Empty, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // 子进程可能已死，Abort 发不出去不是错误。
        }
    }

    private async Task WriteJsonAsync<T>(
        byte type,
        T value,
        JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        await WriteFrameAsync(type, payload, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteFrameAsync(byte type, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        if (payload.Length > SpeechFrameType.MaxFrameLength)
        {
            throw new SpeechProtocolException("上行帧超过 1 MiB 上限");
        }

        var frame = new byte[SpeechFrameType.HeaderLength + payload.Length];
        SpeechFrameCodec.WriteFrame(frame, type, payload.Span);
        await _stdin.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        await _stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static T? TryDeserialize<T>(byte[] payload, JsonTypeInfo<T> typeInfo)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(payload, typeInfo);
        }
        catch (JsonException)
        {
            // 载荷不合规：按缺失处理，由上层决定后续（03 §5「未知字段忽略」的对称处理）。
            return null;
        }
    }

    private static async Task<bool> ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], ct).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }
}
