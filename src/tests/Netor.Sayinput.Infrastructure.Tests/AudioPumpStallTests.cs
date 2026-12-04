using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 采集假死判定的回归用例。
/// 背景：判活曾以「队列读不到块满 5 秒」为依据，但队列读不到块在实践中很常见——
/// 播报静音期（回声门控）块被丢弃、PTT 门控刚打开尚无新块、切句比采集快。
/// 这些情况设备完全正常，重启采集只会打断正在进行的录音。
/// 现在改为看 <see cref="AudioCapture.CallbackCount"/>：只要设备还在回调，就认为设备活着。
/// </summary>
[TestClass]
public sealed class AudioPumpStallTests
{
    /// <summary>旧实现会在 5 秒后误判假死；这里给足 6 秒窗口验证不再重启。</summary>
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(6);

    [TestMethod]
    public async Task 回声静音期块被丢弃不判设备假死()
    {
        // 播报期间 echo guard 丢弃全部块：队列一直为空，但设备回调一直正常。
        var source = new TickingSource(intervalMs: 20);
        var echo = new AlwaysMutedEcho();
        var capture = new AudioCapture(
            source,
            new AudioBlockQueue(8),
            deviceId: null,
            preroll: null,
            echo: echo);
        var logger = new RecordingLogger();
        var pump = new AudioPump(capture, new SilentSegmenter(), new NullIngress(), logger);

        capture.PttGate = true;
        await capture.StartAsync(CancellationToken.None);

        using var stop = new CancellationTokenSource(Window);
        await pump.RunAsync(stop.Token);

        capture.PttGate = false;
        await capture.StopAsync(CancellationToken.None);

        Assert.IsTrue(source.CallbackCount > 100, "设备应在持续回调");
        Assert.AreEqual(0, capture.Queue.Count, "静音期不应有块进入队列");
        Assert.AreEqual(1, source.StartAttempts, "设备正常，不应重启采集");
        Assert.AreEqual(0, logger.Count("判定设备假死"), "不应误判假死");
    }

    [TestMethod]
    public async Task 门控关闭时不判设备假死()
    {
        // 休眠 / 预热：门控关着本来就不该有块。
        var source = new TickingSource(intervalMs: 20);
        var capture = new AudioCapture(source, new AudioBlockQueue(8));
        var logger = new RecordingLogger();
        var pump = new AudioPump(capture, new SilentSegmenter(), new NullIngress(), logger);

        await capture.StartAsync(CancellationToken.None);

        using var stop = new CancellationTokenSource(Window);
        await pump.RunAsync(stop.Token);

        await capture.StopAsync(CancellationToken.None);

        Assert.AreEqual(1, source.StartAttempts, "门控关闭不是故障，不应重启");
    }

    [TestMethod]
    public async Task 设备真实停止回调时仍会重启()
    {
        // 采集线程死了：回调计数不再增长，必须重启才能恢复（FR-AUDIO-09）。
        var source = new TickingSource(intervalMs: 20) { StopAfterFirstTick = true };
        var capture = new AudioCapture(source, new AudioBlockQueue(8));
        var logger = new RecordingLogger();
        var pump = new AudioPump(capture, new SilentSegmenter(), new NullIngress(), logger);

        capture.PttGate = true;
        await capture.StartAsync(CancellationToken.None);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        await pump.RunAsync(stop.Token);

        capture.PttGate = false;
        await capture.StopAsync(CancellationToken.None);

        Assert.IsTrue(source.StartAttempts >= 2, "回调停止后应重启采集");
        Assert.AreEqual(1, logger.Count("判定设备假死"));
    }

    /// <summary>按固定间隔回调的采集源，模拟真实设备持续出声。</summary>
    private sealed class TickingSource : IAudioSource
    {
        private readonly int _intervalMs;
        private readonly CancellationTokenSource _lifetime = new();
        private int _attempts;
        private long _callbacks;
        private bool _running;

        public TickingSource(int intervalMs) => _intervalMs = intervalMs;

        /// <summary>只回调一次就停下：模拟采集线程异常退出。</summary>
        public bool StopAfterFirstTick { get; init; }

        public int StartAttempts => Volatile.Read(ref _attempts);

        public long CallbackCount => Interlocked.Read(ref _callbacks);

        public bool IsRunning => _running;

        public string? ActiveDeviceId => null;

        public IReadOnlyList<AudioDevice> EnumerateDevices() => [];

        public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct)
        {
            Interlocked.Increment(ref _attempts);
            _running = true;
            _ = Task.Run(() => TickAsync(onBlock, _lifetime.Token), CancellationToken.None);
            return Task.CompletedTask;
        }

        private async Task TickAsync(Func<AudioBlock, bool> onBlock, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _running)
            {
                Interlocked.Increment(ref _callbacks);
                onBlock(new AudioBlock(new float[320], 16000, DateTimeOffset.Now));

                if (StopAfterFirstTick)
                {
                    return;
                }

                try
                {
                    await Task.Delay(_intervalMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        public Task StopAsync(CancellationToken ct)
        {
            _running = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            _running = false;
            _lifetime.Cancel();
            _lifetime.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>始终静音的回声门控：模拟 TTS 播报期。</summary>
    private sealed class AlwaysMutedEcho : IEchoGuard
    {
        public bool IsMuted => true;

        public event EventHandler<bool>? MuteChanged
        {
            add { }
            remove { }
        }

        public void BeginPlayback()
        {
        }

        public void EndPlayback(DateTimeOffset endedAt)
        {
        }

        public void CancelPlayback()
        {
        }

        public bool IsMutedAt(DateTimeOffset instant) => true;
    }

    private sealed class SilentSegmenter : ISpeechSegmenter
    {
        public bool HasSpeech => false;

        public AudioSegment? Accept(ReadOnlySpan<float> block, int sampleRate) => null;

        public AudioSegment? Flush(int sampleRate) => null;

        public void Reset()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class NullIngress : IPipelineEventIngress
    {
        public bool TryPost(PipelineEvent pipelineEvent) => true;
    }

    private sealed class RecordingLogger : ILogger<AudioPump>
    {
        private readonly List<string> _messages = [];

        public int Count(string fragment)
        {
            lock (_messages)
            {
                return _messages.Count(message => message.Contains(fragment, StringComparison.Ordinal));
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_messages)
            {
                _messages.Add(formatter(state, exception));
            }
        }
    }
}
