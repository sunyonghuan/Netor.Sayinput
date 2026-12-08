using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Audio;

/// <summary>
/// 助理模式连续采集上行泵（5a 裁定 1/2）：实现 <see cref="IStreamingAudioTap"/> 作为采集旁路，
/// 回调路径只做拷贝 + 非阻塞入队，由后台发送循环把音频帧转发给
/// <see cref="IRealtimeConversationSession.PushInput"/>；不运行 VAD、不等网络、不执行工具。
/// </summary>
/// <remarks>
/// 线程模型：<see cref="Accept"/> 来自音频采集回调线程（单写者）；
/// <see cref="Attach"/> / <see cref="Detach"/> / <see cref="DisposeAsync"/> 来自控制线程。
/// 会话引用用 <see cref="Volatile"/> 读写保证跨线程可见性；
/// 内部复用 <see cref="AudioBlockQueue"/>（单写单读、写满丢最旧并计数，协议 §5 背压）。
/// 下行播放不影响上行：不经听写 VAD / PTT 门控，由绑定方控制开关。
/// 不使用反射与动态代码，兼容 Native AOT。
/// </remarks>
public sealed class AssistantUplinkPump : IStreamingAudioTap, IAsyncDisposable
{
    private readonly AudioBlockQueue _queue;
    private readonly ILogger<AssistantUplinkPump> _logger;

    private IRealtimeConversationSession? _session;
    private CancellationTokenSource? _cts;
    private Task? _sendLoop;
    private int _stopped = 1;
    private int _disposed;

    /// <summary>
    /// 构造上行泵。capacity 为有界队列容量（帧数，协议 §5 默认 100），小于 1 抛
    /// <see cref="ArgumentOutOfRangeException"/>；logger 为 null 时用 NullLogger。
    /// 可独立构造与测试，不依赖 DI。
    /// </summary>
    public AssistantUplinkPump(int capacity = 100, ILogger<AssistantUplinkPump>? logger = null)
    {
        _queue = new AudioBlockQueue(capacity);
        _logger = logger ?? NullLogger<AssistantUplinkPump>.Instance;
    }

    /// <summary>队列写满被丢弃的最旧帧累计数（背压可观测，协议 §5）。</summary>
    public long DroppedCount => _queue.DroppedCount;

    /// <summary>有界队列容量（帧数）。</summary>
    public int Capacity => _queue.Capacity;

    /// <summary>
    /// 采集回调入口（非阻塞）：未绑定会话或已停止时直接丢弃不拷贝；空 span 丢弃；
    /// 否则把 span 拷贝为 float[]（回调缓冲区会复用，必须拷贝）包成 <see cref="AudioBlock"/> 入队，
    /// 写满丢最旧。回调路径不写日志、不抛异常（与 AudioCapture.TapStreaming 同风格，02 §6.1）。
    /// </summary>
    public void Accept(ReadOnlySpan<float> samples, int sampleRate)
    {
        try
        {
            if (Volatile.Read(ref _session) is null || Volatile.Read(ref _stopped) != 0)
            {
                return;
            }

            if (samples.IsEmpty)
            {
                return;
            }

            var block = new AudioBlock(samples.ToArray(), sampleRate, DateTimeOffset.UtcNow);
            _queue.TryWrite(block);
        }
        catch
        {
            // 回调路径不写日志、不抛错：丢一块只是少几个字，不得拖垮采集链。
        }
    }

    /// <summary>
    /// 绑定实时会话并启动后台发送循环（5a 裁定 3）：先 <see cref="Detach"/> 旧绑定
    /// （旧会话迟到帧不得送入新会话），清空队列残留，创建 LinkedCTS 后 Task.Run 启动循环。
    /// 外部 cancellationToken 取消等同 Detach。已 Dispose 后调用抛 <see cref="ObjectDisposedException"/>。
    /// </summary>
    public async Task Attach(IRealtimeConversationSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await Detach().ConfigureAwait(false);

        _queue.Clear();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cts = cts;
        Interlocked.Exchange(ref _stopped, 0);
        Volatile.Write(ref _session, session);

        var token = cts.Token;
        _sendLoop = Task.Run(() => SendLoopAsync(session, token), CancellationToken.None);
        _logger.LogDebug("[AssistantUplink] 已绑定会话并启动上行发送循环（容量 {Capacity}）。", Capacity);
    }

    /// <summary>
    /// 解除绑定（幂等，可重复调用）：置空会话引用并标记停止（Accept 立即丢弃不拷贝）、
    /// 取消 CTS、等待发送循环退出（Task.WhenAny + 2 秒超时保护）、释放 CTS、清空队列。
    /// 超时未退出只记警告，不阻塞控制线程；循环自身吞掉全部异常，不留未观察异常。
    /// </summary>
    public async Task Detach()
    {
        Volatile.Write(ref _session, null);
        Interlocked.Exchange(ref _stopped, 1);

        var cts = Interlocked.Exchange(ref _cts, null);
        var loop = Interlocked.Exchange(ref _sendLoop, null);

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[AssistantUplink] 取消发送循环 CTS 时抛出异常，已忽略。");
            }
        }

        if (loop is not null)
        {
            var winner = await Task.WhenAny(loop, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
            if (winner == loop)
            {
                // 循环内部已捕获全部异常，此处 await 不会抛出。
                await loop.ConfigureAwait(false);
                cts?.Dispose();
            }
            else
            {
                // 超时保护：不阻塞控制线程；循环退出后再释放 CTS，避免使用已释放的 token。
                if (cts is not null)
                {
                    _ = loop.ContinueWith(
                        _ => cts.Dispose(),
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }

                _logger.LogWarning("[AssistantUplink] 发送循环 2 秒内未退出，放弃等待（循环将自行结束）。");
            }
        }
        else
        {
            cts?.Dispose();
        }

        _queue.Clear();
    }

    /// <summary>停止并释放（幂等，Interlocked 门闩）：Detach + 释放 CTS；重复调用无副作用。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await Detach().ConfigureAwait(false);
    }

    /// <summary>
    /// 发送循环（5a 裁定 3/4）：TryRead 取帧即 session.PushInput；无帧时 Task.Delay(10) 轮询
    /// （与既有 HangUpCoreAsync 轮询风格一致，不引入新同步原语）。
    /// 取消（OperationCanceledException）正常退出；PushInput 或其他异常记 LogError 后退出，
    /// 终止本轮绑定，不向上抛、不留未观察异常。
    /// </summary>
    private async Task SendLoopAsync(IRealtimeConversationSession session, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_queue.TryRead(out var block))
                {
                    session.PushInput(block.Samples.Span, block.SampleRate);
                }
                else
                {
                    await Task.Delay(10, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Detach / Dispose / 外部取消：正常退出。
            _logger.LogDebug("[AssistantUplink] 上行发送循环已取消，正常退出。");
        }
        catch (Exception ex)
        {
            // PushInput 抛异常终止本轮绑定；其他异常同样只记日志退出，不向上抛。
            _logger.LogError(ex, "[AssistantUplink] 上行发送循环异常（PushInput 或队列），终止本轮绑定。");
        }
    }
}