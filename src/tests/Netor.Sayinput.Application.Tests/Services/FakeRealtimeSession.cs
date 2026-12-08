using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.Services;

/// <summary>
/// <see cref="IRealtimeConversationSession"/> 的测试夹具：不做真实推理与网络，
/// 只记录调用次数并通过有界 Channel 让测试注入下行事件。
/// </summary>
internal sealed class FakeRealtimeSession : IRealtimeConversationSession
{
    private int _startCount;
    private int _pushCount;
    private int _hangUpCount;
    private int _disposeCount;
    private int _interruptCount;
    private readonly object _pushGate = new();
    private float[]? _lastSamples;
    private int _lastSampleRate;

    /// <summary>下行事件队列：测试用 <see cref="Inject"/> 写入，被测代码经 ReadAsync 读取。</summary>
    private readonly Channel<RealtimeEvent> _events = Channel.CreateBounded<RealtimeEvent>(100);

    /// <summary>StartAsync 调用次数（线程安全计数）。</summary>
    public int StartCount => Volatile.Read(ref _startCount);

    /// <summary>PushInput 调用次数（线程安全计数）。</summary>
    public int PushCount => Volatile.Read(ref _pushCount);

    /// <summary>HangUpAsync 调用次数（线程安全计数）。</summary>
    public int HangUpCount => Volatile.Read(ref _hangUpCount);

    /// <summary>DisposeAsync 调用次数（线程安全计数）。</summary>
    public int DisposeCount => Volatile.Read(ref _disposeCount);

    /// <summary>InterruptOutputAsync 调用次数（线程安全计数）。</summary>
    public int InterruptCount => Volatile.Read(ref _interruptCount);

    /// <summary>可选的 StartAsync 行为钩子：非 null 时在计数后 await 执行。</summary>
    public Func<CancellationToken, Task>? StartBehavior { get; set; }

    /// <summary>可选的 HangUpAsync 行为钩子：非 null 时在计数后 await 执行。</summary>
    public Func<CancellationToken, Task>? HangUpBehavior { get; set; }

    /// <summary>最近一次 PushInput 收到的样本快照；未推送过为 null。</summary>
    public float[]? LastSamples { get { lock (_pushGate) return _lastSamples; } }

    /// <summary>最近一次 PushInput 的采样率；未推送过为 0。</summary>
    public int LastSampleRate { get { lock (_pushGate) return _lastSampleRate; } }

    /// <summary>可选的 PushInput 行为钩子：非 null 时在计数与记录后调用，供测试暂停消费者或抛异常。</summary>
    public Action? PushBehavior { get; set; }

    /// <inheritdoc />
    public bool IsStarted => true;

    /// <inheritdoc />
    public AssistantAudioDirection Direction => AssistantAudioDirection.Duplex;

    /// <summary>向事件队列注入一条下行事件；队列满时静默丢弃（测试夹具不反压）。</summary>
    public void Inject(RealtimeEvent evt) => _events.Writer.TryWrite(evt);

    /// <inheritdoc />
    public async Task StartAsync(RealtimeSessionOptions options, CancellationToken ct)
    {
        Interlocked.Increment(ref _startCount);
        if (StartBehavior is not null)
        {
            await StartBehavior(ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void PushInput(ReadOnlySpan<float> samples, int sampleRate)
    {
        Interlocked.Increment(ref _pushCount);
        lock (_pushGate)
        {
            _lastSamples = samples.ToArray();
            _lastSampleRate = sampleRate;
        }
        PushBehavior?.Invoke();
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<RealtimeEvent> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var evt in _events.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            yield return evt;
        }
    }

    /// <inheritdoc />
    public Task InterruptOutputAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _interruptCount);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task HangUpAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _hangUpCount);
        if (HangUpBehavior is not null)
        {
            await HangUpBehavior(ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref _disposeCount);
        _events.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}