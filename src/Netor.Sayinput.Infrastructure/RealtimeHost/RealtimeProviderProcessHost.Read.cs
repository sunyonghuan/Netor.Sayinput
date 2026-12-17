using System.Diagnostics;
using System.Globalization;
using System.ComponentModel;
using System.Text.Json;
using System.Threading.Channels;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Infrastructure.Realtime;

/// <summary>
/// <see cref="RealtimeProviderProcessHost"/> 的下行读分部（9c 批次 B6；realtime 双工协议 v1 §3–§6）。
/// <para>
/// 线程模型：<see cref="ReadLoopAsync"/> 由 <c>StartAsync</c> 启动，独占 Provider stdout；
/// 解析出的 <see cref="RealtimeEvent"/> 写入无界 <see cref="eventChannel"/>，上层经
/// <see cref="ReadEventsAsync"/> 消费。读循环是唯一的生产者，也是唯一调用
/// <c>eventChannel.Writer.TryComplete</c> 的写侧（释放流程除外）。
/// </para>
/// <para>
/// 会话校验：除 Failed / Closed 外，下行帧的 sessionId 与本实例不一致即丢弃并计数，
/// 不进入事件流（<see cref="DroppedMismatchedSessionCount"/> 供测试断言）。
/// </para>
/// </summary>
public sealed partial class RealtimeProviderProcessHost
{
    /// <summary>下行事件通道：读循环写、上层读。</summary>
    private readonly Channel<RealtimeEvent> eventChannel = Channel.CreateUnbounded<RealtimeEvent>();

    /// <summary>因 sessionId 与本实例不一致而被丢弃的下行帧数。</summary>
    private long droppedMismatchedSession;

    /// <summary>已收到 Ready（0x91）标记：1 表示会话建连完成。</summary>
    private int _ready;

    /// <summary>释放流程只执行一次的标记。</summary>
    private int _disposed;

    /// <summary>因 sessionId 与本实例不一致而被丢弃的下行帧数（供测试与诊断）。</summary>
    internal long DroppedMismatchedSessionCount => Interlocked.Read(ref droppedMismatchedSession);

    /// <summary>
    /// 下行事件流：直接暴露事件通道的读取端。通道在读循环结束（或释放）后完成，
    /// 枚举随之正常结束；<paramref name="ct"/> 取消时枚举抛出 <see cref="OperationCanceledException"/>。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    private partial IAsyncEnumerable<RealtimeEvent> ReadEventsAsync(CancellationToken ct)
    {
        return eventChannel.Reader.ReadAllAsync(ct);
    }

    /// <summary>
    /// 下行读循环：从 Provider stdout 逐帧读取「5 字节帧头 + 载荷」，解析为事件写入通道。
    /// <para>
    /// 退出条件：收到 Closed（0x98）；帧头超限等协议错误；连续未知帧超过
    /// <see cref="RealtimeFrameType.MaxConsecutiveUnknownFrames"/>；stdout EOF 或读异常；令牌取消。
    /// 除已产出 Closed 外，退出时补发 <c>RealtimeClosedEvent(sessionId, "eof")</c>，保证上层总能收尾。
    /// </para>
    /// </summary>
    /// <param name="ct">生命周期令牌。</param>
    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var target = process ?? throw new InvalidOperationException($"实时会话 {sessionId} 尚未启动 Provider 进程");
        var stdout = target.StandardOutput.BaseStream;
        var header = new byte[RealtimeFrameType.HeaderLength];
        var closedEmitted = false;
        var unknownStreak = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                // 1. 读满帧头。一次 read 不等于一帧，必须填满 5 字节。
                var headerRead = await ReadChunkAsync(stdout, header, ct).ConfigureAwait(false);
                if (headerRead == 0)
                {
                    break; // stdout EOF
                }

                var parse = RealtimeFrameCodec.TryReadHeader(header.AsSpan(0, headerRead), out var type, out var payloadLength, out _);
                if (parse == RealtimeFrameParseResult.NeedMoreData)
                {
                    continue;
                }

                if (parse == RealtimeFrameParseResult.ProtocolError)
                {
                    break; // 协议错误：终止通道，不再补发 Failed / Closed（05 §3）
                }

                // 2. 读满载荷；长度上限已由 TryReadHeader 校验。
                var payload = new byte[payloadLength];
                if (payloadLength > 0 && await ReadChunkAsync(stdout, payload, ct).ConfigureAwait(false) < payloadLength)
                {
                    break; // 载荷截断：EOF
                }

                // 3. 按帧类型分发。
                if (!RealtimeFrameType.IsKnown(type))
                {
                    // 未知帧跳过载荷；连续超过上限才判协议错误（05 §3）。
                    if (++unknownStreak > RealtimeFrameType.MaxConsecutiveUnknownFrames)
                    {
                        break;
                    }

                    continue;
                }

                unknownStreak = 0;
                switch (type)
                {
                    case RealtimeFrameType.Ready:
                        OnReadyFrame(payload);
                        break;

                    case RealtimeFrameType.Caption:
                        OnCaptionFrame(payload);
                        break;

                    case RealtimeFrameType.OutputInterrupted:
                        OnOutputInterruptedFrame(payload);
                        break;

                    case RealtimeFrameType.ResponseDone:
                        OnResponseDoneFrame(payload);
                        break;

                    case RealtimeFrameType.ToolCall:
                        OnToolCallFrame(payload);
                        break;

                    case RealtimeFrameType.Failed:
                        OnFailedFrame(payload);
                        break;

                    case RealtimeFrameType.Closed:
                        OnClosedFrame(payload);
                        closedEmitted = true;
                        break;
                }

                // ProcessState（0x90）/ Pong（0x99）不产出事件：首版忽略载荷。

                if (closedEmitted)
                {
                    break; // 终帧之后不得再有该 session 的帧
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 生命周期结束：正常退出。
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or JsonException)
        {
            // stdout 已不可读，或载荷不是合法 JSON：终止通道。
        }
        finally
        {
            // 未收到 Closed（EOF / 异常 / 协议错误 / 取消）时补发 eof，保证上层总能收尾。
            if (!closedEmitted)
            {
                eventChannel.Writer.TryWrite(new RealtimeClosedEvent(sessionId, DescribeEof()));
            }

            eventChannel.Writer.TryComplete();
        }
    }

    /// <summary>
    /// 循环读取直到填满 <paramref name="buffer"/> 或 EOF；返回实际读取字节数（0 表示 EOF）。
    /// </summary>
    /// <param name="stream">Provider stdout。</param>
    /// <param name="buffer">目标缓冲。</param>
    /// <param name="ct">取消令牌。</param>
    private static async Task<int> ReadChunkAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    /// <summary>
    /// 反序列化下行 JSON 载荷；载荷类型必须已在 <see cref="RealtimeJsonContext"/> 登记（AOT 兼容）。
    /// </summary>
    /// <typeparam name="T">载荷类型。</typeparam>
    /// <param name="payload">UTF-8 JSON 字节。</param>
    /// <param name="typeInfo">源生成的元数据。</param>
    private static T Deserialize<T>(byte[] payload, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        return JsonSerializer.Deserialize(payload, typeInfo)
            ?? throw new JsonException("下行载荷为 JSON null");
    }

    /// <summary>
    /// 校验下行帧的 sessionId 与本实例一致；不一致则计数并返回 false（帧被丢弃）。
    /// </summary>
    /// <param name="frameSessionId">帧载荷中的 sessionId。</param>
    private bool IsOwnSession(string? frameSessionId)
    {
        if (string.Equals(frameSessionId, sessionId, StringComparison.Ordinal))
        {
            return true;
        }

        Interlocked.Increment(ref droppedMismatchedSession);
        return false;
    }

    /// <summary>0x91 Ready：不产出事件，仅标记会话建连完成；sessionId 不一致的 Ready 忽略。</summary>
    /// <param name="payload">UTF-8 JSON 字节。</param>
    private void OnReadyFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.ReadyPayload);
        if (!IsOwnSession(p.SessionId))
        {
            return;
        }

        Volatile.Write(ref _ready, 1);
    }

    /// <summary>0x93 Caption：映射为 <see cref="RealtimeCaptionEvent"/>；phase == "final" 视为终稿。</summary>
    /// <param name="payload">UTF-8 JSON 字节。</param>
    private void OnCaptionFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.CaptionPayload);
        if (!IsOwnSession(p.SessionId))
        {
            return;
        }

        var caption = new AssistantCaption(
            p.SessionId,
            p.ResponseId,
            p.TurnId,
            p.Text,
            string.Equals(p.Phase, "final", StringComparison.Ordinal),
            DateTimeOffset.UtcNow);
        eventChannel.Writer.TryWrite(new RealtimeCaptionEvent(p.SessionId, caption));
    }

    /// <summary>0x94 OutputInterrupted：映射为 <see cref="RealtimeOutputInterruptedEvent"/>；reason 原样传递。</summary>
    /// <param name="payload">UTF-8 JSON 字节。</param>
    private void OnOutputInterruptedFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.OutputInterruptedPayload);
        if (!IsOwnSession(p.SessionId))
        {
            return;
        }

        eventChannel.Writer.TryWrite(new RealtimeOutputInterruptedEvent(p.SessionId, p.ResponseId, p.TurnId, p.Reason));
    }

    /// <summary>0x95 ResponseDone：映射为 <see cref="RealtimeResponseDoneEvent"/>；status 原样传递。</summary>
    /// <param name="payload">UTF-8 JSON 字节。</param>
    private void OnResponseDoneFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.ResponseDonePayload);
        if (!IsOwnSession(p.SessionId))
        {
            return;
        }

        eventChannel.Writer.TryWrite(new RealtimeResponseDoneEvent(p.SessionId, p.ResponseId, p.Status));
    }

    /// <summary>0x96 ToolCall：映射为 <see cref="RealtimeToolCallEvent"/>；参数为 JSON 对象文本，原样传递。</summary>
    /// <param name="payload">UTF-8 JSON 字节。</param>
    private void OnToolCallFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.ToolCallPayload);
        if (!IsOwnSession(p.SessionId))
        {
            return;
        }

        var call = new AssistantToolCall(p.SessionId, p.ResponseId, p.CallId, p.Name, p.Arguments);
        eventChannel.Writer.TryWrite(new RealtimeToolCallEvent(p.SessionId, call));
    }

    /// <summary>0x97 Failed：映射为 <see cref="RealtimeFailedEvent"/>；不做 sessionId 校验，载荷 sessionId 缺失时回退本实例。</summary>
    /// <param name="payload">UTF-8 JSON 字节。</param>
    private void OnFailedFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.FailedPayload);
        // Failed 后子进程多半随即退出，stderr 往往还带着真正的失败原因；短暂等待后把它并入消息。
        var detail = WaitStderrTail();
        var message = detail.Length > 0 ? p.Message + "｜stderr: " + detail : p.Message;
        eventChannel.Writer.TryWrite(new RealtimeFailedEvent(
            p.SessionId ?? sessionId,
            p.Code.ToString(CultureInfo.InvariantCulture),
            message,
            !p.Recoverable));
    }

    /// <summary>0x98 Closed：映射为 <see cref="RealtimeClosedEvent"/>；不做 sessionId 校验。</summary>
    /// <param name="payload">UTF-8 JSON 字节。</param>
    private void OnClosedFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.ClosedPayload);
        eventChannel.Writer.TryWrite(new RealtimeClosedEvent(p.SessionId, p.Reason));
    }

    /// <summary>持续读取子进程 stderr，只保留末尾若干字符供关闭原因诊断；不写日志、不抛异常。</summary>
    private async Task DrainStderrAsync(Process target)
    {
        try
        {
            var buf = new byte[1024];
            while (true)
            {
                var read = await target.StandardError.BaseStream.ReadAsync(buf).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                var text = System.Text.Encoding.UTF8.GetString(buf, 0, read);
                lock (_stderrGate)
                {
                    _stderrTail.Append(text);
                    if (_stderrTail.Length > StderrTailMax)
                    {
                        _stderrTail.Remove(0, _stderrTail.Length - StderrTailMax);
                    }
                }
            }
        }
        catch (Exception)
        {
            // 诊断通道失败不影响会话。
        }
    }

    /// <summary>等待 stderr 短暂刷新并返回尾部（最多约 300ms），用于 Failed 帧带上子进程的诊断原因。</summary>
    private string WaitStderrTail()
    {
        // 子进程先写「上游建连失败: …」再发 Failed 帧，但 stderr 是另一条管道，到达可能晚于 stdout 帧；
        // 固定等一小段时间，取最终尾部，避免只拿到更早的「就绪」行而漏掉真正原因。
        Thread.Sleep(400);
        return StderrTail();
    }

    private string StderrTail()
    {
        lock (_stderrGate)
        {
            return _stderrTail.ToString().Trim();
        }
    }

    /// <summary>把「stdout 提前结束」翻译成带退出码与 stderr 尾部的关闭原因，便于上层日志定位。</summary>
    private string DescribeEof()
    {
        string tail;
        lock (_stderrGate)
        {
            tail = _stderrTail.ToString().Trim();
        }

        var code = -1;
        try
        {
            code = process?.HasExited == true ? process.ExitCode : -1;
        }
        catch (Exception)
        {
            // 进程句柄已释放：按未知退出码处理。
        }

        if (code == 0 && tail.Length == 0)
        {
            return "eof";
        }

        var summary = "eof(exit=" + code + (tail.Length > 0 ? ", stderr=" + tail : string.Empty) + ")";
        return summary.Length > 600 ? summary[..600] : summary;
    }

    /// <summary>
    /// 释放流程（幂等）：取消生命周期令牌、完成事件通道、关闭 stdin 并结束 Provider 进程，最后释放同步原语。
    /// </summary>
    private partial ValueTask DisposeCoreAsync()
    {
        if (Interlocked.CompareExchange(ref _disposed, 1, 0) != 0)
        {
            return ValueTask.CompletedTask;
        }

        // 1. 先取消令牌：写循环立即退出；读循环在下次读取时退出。
        lifetimeCts?.Cancel();

        // 2. 关闭事件通道：上层枚举正常结束。
        eventChannel.Writer.TryComplete();

        // 3. 结束 Provider 进程：先关 stdin 让其自然退出，仍在运行则杀整棵进程树。
        var target = process;
        if (target is not null)
        {
            try
            {
                target.StandardInput.Close();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // stdin 已关闭或进程已退出：忽略。
            }

            try
            {
                if (!target.HasExited)
                {
                    target.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // 进程已退出或无法终止：释放时不再抛出。
            }

            target.Dispose();
            process = null;
        }

        // 4. 释放同步原语。
        lifetimeCts?.Dispose();
        lifetimeCts = null;
        stdinWriteLock.Dispose();
        stateLock.Dispose();

        return ValueTask.CompletedTask;
    }
}
