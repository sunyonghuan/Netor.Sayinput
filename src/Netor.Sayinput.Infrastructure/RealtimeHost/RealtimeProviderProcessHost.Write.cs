using System.Buffers.Binary;
using System.Text.Json;
using Netor.Sayinput.Domain.Realtime;
using System.Threading.Channels;

namespace Netor.Sayinput.Infrastructure.Realtime;

/// <summary>
/// <see cref="RealtimeProviderProcessHost"/> 的上行写分部（9c 批次 B5；realtime 双工协议 v1 §4）。
/// <para>
/// 线程模型：<see cref="EnqueueInput"/> 由采集线程调用，只做 PCM16 转换、定长分帧与非阻塞入队；
/// <see cref="WriteLoopAsync"/> 优先写控制帧，打断帧绕过队列直写。
/// 所有已编码整帧经 <see cref="WriteFrameAsync"/> 写入，与主文件 <c>SendControlFrameAsync</c> 共用
/// <c>stdinWriteLock</c>，保证帧不交错。
/// </para>
/// </summary>
public sealed partial class RealtimeProviderProcessHost
{
    /// <summary>每个 InputAudio 帧的样本数（640 字节 PCM16 / 2）。</summary>
    private const int InputPcmSamples = RealtimeFrameType.InputPcmBytes / 2;

    private readonly Channel<OutboundControlFrame> controlQueue = Channel.CreateBounded<OutboundControlFrame>(
        new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    // 两个入口只需合并唤醒一次；写泵每轮先检查两个队列，避免为另一侧遗留等待。
    private readonly Channel<byte> writeSignal = Channel.CreateBounded<byte>(
        new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    /// <summary>
    /// 控制队列中的一帧：已编码整帧 + 写出完成信号（true 表示 WriteAsync 与 FlushAsync 均已完成）。
    /// 「被写循环取走」不等于「已写出」，挂断必须据此判定写出结果而不是轮询队列是否为空。
    /// </summary>
    private sealed class OutboundControlFrame
    {
        /// <summary>按已编码整帧构造待写控制帧。</summary>
        /// <param name="bytes">含 5 字节帧头的完整帧。</param>
        public OutboundControlFrame(byte[] bytes) => Bytes = bytes;

        /// <summary>含 5 字节帧头的完整帧。</summary>
        public byte[] Bytes { get; }

        /// <summary>写出完成信号：写成功后置 true；写失败或写循环退出时置 false。</summary>
        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private long writeFailureCount;
    private readonly object pcmBufferLock = new object();
    private readonly byte[] pcmBuffer = new byte[RealtimeFrameType.InputPcmBytes];
    private int pcmBufferLength;
    private long droppedInput;

    private bool CanAcceptInput => _inputPhase != InputPhase.Stopped && IsStarted &&
        !BusinessRevoked.IsCancellationRequested && WriteFailureCount == 0;

    /// <summary>因队满或停送而丢弃的完整输入帧数（含已出队但尚未进入写入的帧）。</summary>
    internal long DroppedInputCount => Interlocked.Read(ref droppedInput);

    /// <summary>打断直写与写泵共享的 stdin 故障次数，每个会话至多记一次。</summary>
    internal long WriteFailureCount => Interlocked.Read(ref writeFailureCount);

    /// <summary>仅供测试在写锁内替代整帧写入与刷新；默认使用 Provider stdin。</summary>
    internal Func<byte[], CancellationToken, Task>? FrameWriteOverride { get; set; }

    /// <summary>
    /// 非阻塞入队一段采集音频：float 样本转 PCM16（小端），按 640 字节定长分帧，
    /// 残余字节保留到下次调用。采样率必须是协议固定的 16000 Hz 单声道，否则属调用方错误。
    /// </summary>
    /// <param name="samples">单声道 float 样本，范围外值裁剪到 [-1, 1]。</param>
    /// <param name="sampleRate">采样率，协议固定 16000。</param>
    partial void EnqueueInput(ReadOnlySpan<float> samples, int sampleRate)
    {
        if (sampleRate != 16000)
        {
            throw new ArgumentException($"上行采样率必须为 16000 Hz，实际 {sampleRate}", nameof(sampleRate));
        }

        if (samples.IsEmpty || !CanAcceptInput)
        {
            return;
        }

        lock (pcmBufferLock)
        {
            var offset = 0;
            while (offset < samples.Length && CanAcceptInput)
            {
                // 1. 用本次样本填满缓冲区残余。
                var take = Math.Min(samples.Length - offset, InputPcmSamples - (pcmBufferLength >> 1));
                WritePcm16(samples.Slice(offset, take), pcmBuffer.AsSpan(pcmBufferLength));
                offset += take;
                pcmBufferLength += take * 2;

                // 2. 未满一帧：残余留到下次调用。
                if (pcmBufferLength != RealtimeFrameType.InputPcmBytes)
                {
                    continue;
                }

                // 3. 编码整帧入队。队列配置 DropOldest，满时丢最旧帧并计数。
                if (audioQueue.Writer.TryWrite(RealtimeFrameCodec.EncodeInputAudio(sessionId, pcmBuffer)))
                {
                    writeSignal.Writer.TryWrite(0);
                }

                pcmBufferLength = 0;
            }
        }
    }

    /// <summary>
    /// 把 float 样本写入小端 PCM16：裁剪到 [-1, 1]，乘 32767 后四舍五入。
    /// </summary>
    private static void WritePcm16(ReadOnlySpan<float> samples, Span<byte> destination)
    {
        for (var i = 0; i < samples.Length; i++)
        {
            var value = Math.Clamp(samples[i], -1f, 1f) * 32767f;
            var pcm = (short)Math.Clamp(MathF.Round(value), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(destination[(i * 2)..], pcm);
        }
    }

    /// <summary>
    /// 发送 InterruptOutput（0x14）：取消当前回复。打断须尽快生效，直接写入而不排在已入队的音频帧之后。
    /// </summary>
    private partial async Task InterruptOutputCoreAsync(CancellationToken ct)
    {
        // 打断绕过控制 FIFO，必须单独检查 SessionOpen 已发布。
        if (!IsStarted || BusinessRevoked.IsCancellationRequested)
        {
            return;
        }

        var payload = new InterruptOutputPayload
        {
            SessionId = sessionId,
            // 协议未规定本地如何得知当前回复标识：空串表示取消当前进行中的回复。
            ResponseId = string.Empty,
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, RealtimeJsonContext.Default.InterruptOutputPayload);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, BusinessRevoked);
        try
        {
            await WriteFrameAsync(RealtimeFrameCodec.Encode(RealtimeFrameType.InterruptOutput, json), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (BusinessRevoked.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // 等写锁期间会话已结束。
        }
    }

    private enum ControlAdmission { Enqueued, Stopped, WriterClosed, Overloaded }

    private ControlAdmission EnqueueControl(OutboundControlFrame frame)
    {
        lock (_eventGate)
        {
            return IsStarted && _revocation is null ? EnqueueControlUnderGate(frame) : ControlAdmission.Stopped;
        }
    }

    // 仅启动方可在发布 IsStarted 前补排 0x12；所有入口共用故障、容量和唤醒逻辑。
    private ControlAdmission EnqueueControlUnderGate(OutboundControlFrame frame)
    {
        // 故障封写后队列可能尚未排空，不能把拒写误判为过载。
        if (WriteFailureCount != 0 || controlQueue.Reader.Completion.IsCompleted)
        {
            return ControlAdmission.WriterClosed;
        }

        if (writeLoop.IsCompleted)
        {
            return ControlAdmission.Stopped;
        }

        if (!controlQueue.Writer.TryWrite(frame))
        {
            FailOverloaded();
            return ControlAdmission.Overloaded;
        }

        writeSignal.Writer.TryWrite(0);
        return ControlAdmission.Enqueued;
    }

    /// <summary>
    /// 发送 SessionClose（0x15，reason=hangUp），仅在写出成功后等待 Provider 的 Closed。
    /// 在途启动、写确认与读循环共用 6 秒总预算。
    /// </summary>
    private partial async Task HangUpCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (BusinessRevoked.IsCancellationRequested)
        {
            return;
        }

        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct, BusinessRevoked);
        deadlineCts.CancelAfter(TimeSpan.FromSeconds(6));

        try
        {
            if (!await WaitForSessionOpenAsync(deadlineCts.Token).ConfigureAwait(false) || writeLoop.IsCompleted)
            {
                return;
            }

            var payload = new SessionClosePayload { SessionId = sessionId, Reason = "hangUp" };
            var json = JsonSerializer.SerializeToUtf8Bytes(payload, RealtimeJsonContext.Default.SessionClosePayload);
            var pending = new OutboundControlFrame(RealtimeFrameCodec.Encode(RealtimeFrameType.SessionClose, json));
            ct.ThrowIfCancellationRequested();
            if (EnqueueControl(pending) != ControlAdmission.Enqueued)
            {
                return;
            }

            var written = await pending.Completion.Task.WaitAsync(deadlineCts.Token).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!written)
            {
                return;
            }

            // SessionClose 已写出后，打断直写仍可能断管；此时不必等活跃的读端关闭。
            var ended = await Task.WhenAny(readLoop, writeLoop).WaitAsync(deadlineCts.Token).ConfigureAwait(false);
            await ended.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadlineCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // 预算耗尽或宿主撤权均正常收尾；调用方取消向外传播。
            return;
        }
    }

    private byte[]? TakeInputFrame()
    {
        lock (_eventGate)
        {
            if (_inputPhase == InputPhase.Stopped || !audioQueue.Reader.TryRead(out var frame))
            {
                return null;
            }

            _inputPhase = InputPhase.AwaitingWrite;
            return frame;
        }
    }

    /// <summary>
    /// 上行写循环：控制帧优先，其次音频帧；两者都空时等待任一队列有数据。
    /// 令牌取消或 stdin 不可写时退出；退出前排空控制队列并把全部未写出的帧标记为失败。
    /// </summary>
    private async Task WriteLoopAsync(CancellationToken ct)
    {
        OutboundControlFrame? pending = null;
        try
        {
            while (!ct.IsCancellationRequested && WriteFailureCount == 0)
            {
                if (controlQueue.Reader.TryRead(out pending))
                {
                    await WriteFrameAsync(pending.Bytes, ct).ConfigureAwait(false);
                    pending.Completion.TrySetResult(true);
                    pending = null;
                    continue;
                }

                if (TakeInputFrame() is { } frame)
                {
                    await WriteFrameAsync(frame, ct).ConfigureAwait(false);
                    continue;
                }

                await writeSignal.Reader.ReadAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || BusinessRevoked.IsCancellationRequested)
        {
            // 生命周期结束：正常退出。
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // WriteFrameAsync 已在释放写锁前封写；仅由写泵在 finally 结清在途及排队帧。
            return;
        }
        finally
        {
            // 先封队再排空：并发入队要么被拒绝，要么必定有写出结果。
            lock (_eventGate)
            {
                controlQueue.Writer.TryComplete();
                // 在途挂断也要等封队后再唤醒，避免调用方立即回送时仍能入队。
                pending?.Completion.TrySetResult(false);
                while (controlQueue.Reader.TryRead(out var unwritten))
                {
                    unwritten.Completion.TrySetResult(false);
                }
            }
        }
    }

    /// <summary>
    /// 把一个已编码的完整帧写入 Provider stdin 并刷新；与 <c>SendControlFrameAsync</c> 共用
    /// <c>stdinWriteLock</c>，保证帧内容不交错。
    /// </summary>
    /// <param name="frame">含 5 字节帧头的完整帧。</param>
    /// <param name="ct">取消令牌。</param>
    private async Task WriteFrameAsync(byte[] frame, CancellationToken ct)
    {
        await stdinWriteLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 已出队的帧仍可能在等写锁，取得写锁后重新检查权限。
            ct.ThrowIfCancellationRequested();
            BusinessRevoked.ThrowIfCancellationRequested();
            if (WriteFailureCount != 0)
            {
                throw new IOException($"实时会话 {sessionId} 写入通道已关闭");
            }

            if (frame[0] == RealtimeFrameType.InputAudio && !TryBeginInputWrite())
            {
                return;
            }

            if (FrameWriteOverride is { } writeFrame)
            {
                await writeFrame(frame, ct).ConfigureAwait(false);
                return;
            }

            var target = process ?? throw new InvalidOperationException($"实时会话 {sessionId} 尚未启动 Provider 进程");
            await target.StandardInput.BaseStream.WriteAsync(frame, ct).ConfigureAwait(false);
            await target.StandardInput.BaseStream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            SealFailedWriter();
            throw;
        }
        finally
        {
            stdinWriteLock.Release();
        }
    }

    // 持有写锁时与控制帧入队互斥。只封 stdin，不撤销业务令牌或停止 stdout。
    private void SealFailedWriter()
    {
        lock (_eventGate)
        {
            if (Interlocked.CompareExchange(ref writeFailureCount, 1, 0) != 0)
            {
                return;
            }

            controlQueue.Writer.TryComplete();
            audioQueue.Writer.TryComplete();
            // 直写失败时写泵可能正空等；唤醒唯一读者，由它统一结清挂断。
            writeSignal.Writer.TryWrite(0);
        }
    }

    /// <summary>
    /// 把工具执行结果回送给 Provider（0x13 ToolResult）：成功带 output，失败带 error.code/message。
    /// </summary>
    /// <remarks>正常入队不等待写出；过载由事件流报告一次，撤权后停止回送。</remarks>
    /// <exception cref="IOException">会话尚未撤权，但打断直写或写泵已因故障封写。</exception>
    /// <param name="result">工具执行结果，须绑定原 sessionId/responseId/callId。</param>
    /// <param name="ct">取消令牌。</param>
    public Task SendToolResultAsync(AssistantToolResult result, CancellationToken ct)
    {
        if (BusinessRevoked.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled(ct);
        }

        var payload = new ToolResultPayload
        {
            SessionId = result.SessionId,
            ResponseId = result.ResponseId,
            CallId = result.CallId,
            Success = result.Success,
            Output = result.Success ? result.ResultJson : null,
            Error = result.Success ? null : new RealtimeToolErrorPayload { Code = 2009, Message = result.Error ?? "工具执行失败" },
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, RealtimeJsonContext.Default.ToolResultPayload);
        var frame = new OutboundControlFrame(RealtimeFrameCodec.Encode(RealtimeFrameType.ToolResult, json));
        return EnqueueControl(frame) == ControlAdmission.WriterClosed
            ? Task.FromException(new IOException($"实时会话 {sessionId} 写入通道已关闭，无法回送工具结果"))
            : Task.CompletedTask;
    }
}
