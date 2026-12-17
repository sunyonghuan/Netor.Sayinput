using System.Buffers.Binary;
using System.Text.Json;
using Netor.Sayinput.Domain.Realtime;
using System.Threading.Channels;

namespace Netor.Sayinput.Infrastructure.Realtime;

/// <summary>
/// <see cref="RealtimeProviderProcessHost"/> 的上行写分部（9c 批次 B5；realtime 双工协议 v1 §4）。
/// <para>
/// 线程模型：<see cref="EnqueueInput"/> 由采集线程调用，只做 PCM16 转换、定长分帧与非阻塞入队；
/// stdin 写入由 <see cref="WriteLoopAsync"/> 独占，控制帧优先于音频帧。
/// 所有已编码整帧经 <see cref="WriteFrameAsync"/> 写入，与主文件 <c>SendControlFrameAsync</c> 共用
/// <c>stdinWriteLock</c>，保证帧不交错。
/// </para>
/// </summary>
public sealed partial class RealtimeProviderProcessHost
{
    /// <summary>每个 InputAudio 帧的样本数（640 字节 PCM16 / 2）。</summary>
    private const int InputPcmSamples = RealtimeFrameType.InputPcmBytes / 2;

    private readonly Channel<byte[]> audioQueue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Channel<OutboundControlFrame> controlQueue = Channel.CreateUnbounded<OutboundControlFrame>();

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

    /// <summary>因 audioQueue 满而被丢弃的输入音频帧数（供测试与诊断）。</summary>
    internal long DroppedInputCount => Interlocked.Read(ref droppedInput);

    /// <summary>写循环因管道故障或流已释放而退出的次数。</summary>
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

        if (samples.IsEmpty)
        {
            return;
        }

        lock (pcmBufferLock)
        {
            var offset = 0;
            while (offset < samples.Length)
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
                if (audioQueue.Reader.Count >= 100)
                {
                    Interlocked.Increment(ref droppedInput);
                }

                audioQueue.Writer.TryWrite(RealtimeFrameCodec.EncodeInputAudio(sessionId, pcmBuffer));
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
        var payload = new InterruptOutputPayload
        {
            SessionId = sessionId,
            // 协议未规定本地如何得知当前回复标识：空串表示取消当前进行中的回复。
            ResponseId = string.Empty,
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, RealtimeJsonContext.Default.InterruptOutputPayload);
        await WriteFrameAsync(RealtimeFrameCodec.Encode(RealtimeFrameType.InterruptOutput, json), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 发送 SessionClose（0x15，reason=hangUp），仅在写出成功后等待 Provider 的 Closed。
    /// 写确认与读循环共用 6 秒总预算。
    /// </summary>
    private partial async Task HangUpCoreAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // 启动前 writeLoop 为已完成任务，不能给将来启动的会话遗留挂断帧。
        if (writeLoop.IsCompleted)
        {
            return;
        }

        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadlineCts.CancelAfter(TimeSpan.FromSeconds(6));

        var payload = new SessionClosePayload
        {
            SessionId = sessionId,
            Reason = "hangUp",
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, RealtimeJsonContext.Default.SessionClosePayload);
        var pending = new OutboundControlFrame(RealtimeFrameCodec.Encode(RealtimeFrameType.SessionClose, json));
        ct.ThrowIfCancellationRequested();
        if (!controlQueue.Writer.TryWrite(pending))
        {
            // 写循环在启动检查之后封队，已无消费者。
            return;
        }

        try
        {
            var written = await pending.Completion.Task.WaitAsync(deadlineCts.Token).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!written)
            {
                return;
            }

            await readLoop.WaitAsync(deadlineCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadlineCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // 仅预算耗尽时交由释放流程收尾；调用方取消向外传播。
            return;
        }
    }

    /// <summary>
    /// 上行写循环：控制帧优先，其次音频帧；两者都空时等待任一队列有数据。
    /// 令牌取消或 stdin 不可写时退出；退出前排空控制队列并把全部未写出的帧标记为失败。
    /// </summary>
    private async Task WriteLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (controlQueue.Reader.TryRead(out var pending))
                {
                    await WriteControlFrameAsync(pending, ct).ConfigureAwait(false);
                    continue;
                }

                if (audioQueue.Reader.TryRead(out var frame))
                {
                    await WriteFrameAsync(frame, ct).ConfigureAwait(false);
                    continue;
                }

                var controlWait = controlQueue.Reader.WaitToReadAsync(ct).AsTask();
                var audioWait = audioQueue.Reader.WaitToReadAsync(ct).AsTask();
                await Task.WhenAny(controlWait, audioWait).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 生命周期结束：正常退出。
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            Interlocked.Increment(ref writeFailureCount);
        }
        finally
        {
            // 先封队再排空：并发入队要么被拒绝，要么必定有写出结果。
            controlQueue.Writer.TryComplete();
            while (controlQueue.Reader.TryRead(out var unwritten))
            {
                unwritten.Completion.TrySetResult(false);
            }
        }
    }

    /// <summary>
    /// 写出一帧控制帧并把结果写入它的完成信号：写出成功置 true，
    /// stdin 不可写置 false 并继续向外抛出，由写循环统一收尾。
    /// </summary>
    /// <param name="pending">待写控制帧。</param>
    /// <param name="ct">生命周期令牌。</param>
    private async Task WriteControlFrameAsync(OutboundControlFrame pending, CancellationToken ct)
    {
        try
        {
            await WriteFrameAsync(pending.Bytes, ct).ConfigureAwait(false);
            pending.Completion.TrySetResult(true);
        }
        catch (Exception)
        {
            // 任何失败都结束完成信号，挂断据此判定「未写出」，不依赖异常类型。
            pending.Completion.TrySetResult(false);
            throw;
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
            if (FrameWriteOverride is { } writeFrame)
            {
                await writeFrame(frame, ct).ConfigureAwait(false);
                return;
            }

            var target = process ?? throw new InvalidOperationException($"实时会话 {sessionId} 尚未启动 Provider 进程");
            await target.StandardInput.BaseStream.WriteAsync(frame, ct).ConfigureAwait(false);
            await target.StandardInput.BaseStream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            stdinWriteLock.Release();
        }
    }

    /// <summary>
    /// 把工具执行结果回送给 Provider（0x13 ToolResult）：成功带 output，失败带 error.code/message。
    /// </summary>
    /// <param name="result">工具执行结果，须绑定原 sessionId/responseId/callId。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task SendToolResultAsync(AssistantToolResult result, CancellationToken ct)
    {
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
        await controlQueue.Writer.WriteAsync(frame, ct).ConfigureAwait(false);
    }
}