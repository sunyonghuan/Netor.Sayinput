using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 采集判活与重启退避。回归背景：设备缺失时旧实现每秒重试一次，
/// 日志里出现 2354 条同样的「WASAPI 采集线程异常退出」，用户也看不出是没插麦克风。
/// </summary>
[TestClass]
public sealed class AudioPumpTests
{
    [TestMethod]
    public async Task 设备缺失时按退避重试而不是每秒重试()
    {
        var source = new FailingSource(failuresBeforeSuccess: int.MaxValue);
        var logger = new CountingLogger();
        var pump = new AudioPump(source.AsCapture(), new SilentSegmenter(), new NullIngress(), logger);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3.6));
        await pump.RunAsync(stop.Token);

        // 1 秒判活一次 + 1 秒退避：3.6 秒窗口内只应尝试两次；每秒重试会达到 3 次。
        Assert.AreEqual(2, source.StartAttempts);
    }

    [TestMethod]
    public async Task 设备缺失只提示一次不刷日志()
    {
        var source = new FailingSource(failuresBeforeSuccess: int.MaxValue);
        var logger = new CountingLogger();
        var pump = new AudioPump(source.AsCapture(), new SilentSegmenter(), new NullIngress(), logger);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3.6));
        await pump.RunAsync(stop.Token);

        Assert.AreEqual(1, logger.Count("没有可用的录音设备"), "同一次设备缺失不应反复写日志");
        Assert.AreEqual(0, logger.Count("采集重启失败"), "设备缺失不算异常失败，不应写成 ERROR");
    }

    [TestMethod]
    public async Task 设备插回后自动恢复采集()
    {
        // 首次打不开（用户还没插麦克风），下一次判活时设备已经在，必须能自己恢复。
        var source = new FailingSource(failuresBeforeSuccess: 1);
        var logger = new CountingLogger();
        var pump = new AudioPump(source.AsCapture(), new SilentSegmenter(), new NullIngress(), logger);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3.2));
        await pump.RunAsync(stop.Token);

        Assert.IsTrue(source.IsRunning, "设备恢复后采集应重新运行");
        Assert.AreEqual(2, source.StartAttempts);
    }

    /// <summary>前 N 次 StartAsync 抛设备缺失，之后成功；记录尝试次数。</summary>
    private sealed class FailingSource : IAudioSource
    {
        private readonly int _failuresBeforeSuccess;
        private int _attempts;
        private bool _running;

        public FailingSource(int failuresBeforeSuccess) => _failuresBeforeSuccess = failuresBeforeSuccess;

        public int StartAttempts => Volatile.Read(ref _attempts);

        public bool IsRunning => _running;

        public string? ActiveDeviceId => null;

        public IReadOnlyList<AudioDevice> EnumerateDevices() => [];

        public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct)
        {
            var attempt = Interlocked.Increment(ref _attempts);
            if (attempt <= _failuresBeforeSuccess)
            {
                throw new AudioDeviceUnavailableException("系统没有默认录音设备。", new InvalidOperationException("0x80070490"));
            }

            _running = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct)
        {
            _running = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            _running = false;
            return ValueTask.CompletedTask;
        }

        public AudioCapture AsCapture() => new(this, new AudioBlockQueue(4));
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

    private sealed class CountingLogger : ILogger<AudioPump>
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
