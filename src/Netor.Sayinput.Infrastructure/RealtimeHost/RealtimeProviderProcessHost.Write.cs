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
    private readonly Channel<byte[]> controlQueue = Channel.CreateUnbounded<byte[]>();
    private readonly object pcmBufferLock = new object();
    private readonly byte[] pcmBuffer = new byte[RealtimeFrameType.InputPcmBytes];
    private int pcmBufferLength;
    private long droppedInput;

    /// <summary>因 audioQueue 满而被丢弃的输入音频帧数（供测试与诊断）。</summary>
    internal long DroppedInputCount => Interlocked.Read(ref droppedInput);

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
    /// 发送 SessionClose（0x15，reason=hangUp），等写循环把它写出，再等读循环结束（Provider 回 Closed）。
    /// </summary>
    private partial async Task HangUpCoreAsync(CancellationToken ct)
    {
        var payload = new SessionClosePayload
        {
            SessionId = sessionId,
            Reason = "hangUp",
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, RealtimeJsonContext.Default.SessionClosePayload);
        await controlQueue.Writer.WriteAsync(RealtimeFrameCodec.Encode(RealtimeFrameType.SessionClose, json), ct).ConfigureAwait(false);

        // 1. 写循环只在生命周期取消时退出；此处轮询到 SessionClose 已被写循环取走。
        while (controlQueue.Reader.TryPeek(out _))
        {
            await Task.Delay(10, ct).ConfigureAwait(false);
        }

        // 2. 读循环最多等 6 秒：Provider 未按时关闭时不无限阻塞。
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            await readLoop.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 超时：视为 Provider 未按时关闭，由释放流程结束进程。
        }
    }

    /// <summary>
    /// 上行写循环：控制帧优先，其次音频帧；两者都空时等待任一队列有数据。
    /// 令牌取消或 stdin 不可写时退出。
    /// </summary>
    private async Task WriteLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (controlQueue.Reader.TryRead(out var frame) || audioQueue.Reader.TryRead(out frame))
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
            // stdin 已不可写（Provider 已退出或管道已关闭）：由读循环 / 释放流程收尾。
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
        var target = process ?? throw new InvalidOperationException($"实时会话 {sessionId} 尚未启动 Provider 进程");

        await stdinWriteLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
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
        await controlQueue.Writer.WriteAsync(RealtimeFrameCodec.Encode(RealtimeFrameType.ToolResult, json), ct).ConfigureAwait(false);
    }
}