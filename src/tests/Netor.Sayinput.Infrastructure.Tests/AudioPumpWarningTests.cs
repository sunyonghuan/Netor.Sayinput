using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 采集故障进 UI（FR-AUDIO-09）。回归背景：旧实现只写日志，界面停在「正在说话…」，
/// 用户看不到「没有麦克风」，只能去翻日志才知道原因。
/// </summary>
[TestClass]
public sealed class AudioPumpWarningTests
{
    [TestMethod]
    public async Task 设备缺失会上报用户可见提示()
    {
        var source = new FailingSource(failuresBeforeSuccess: int.MaxValue);
        var ingress = new RecordingIngress();
        var pump = new AudioPump(source.AsCapture(), new SilentSegmenter(), ingress);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2.4));
        await pump.RunAsync(stop.Token);

        var warnings = ingress.Events.OfType<WarningRaisedEvent>().ToArray();
        Assert.AreEqual(1, warnings.Length, "同一故障段只应提示一次");
        Assert.AreEqual(AudioWarnings.DeviceMissing, warnings[0].Text);
    }

    [TestMethod]
    public async Task 设备打开失败与设备缺失给不同提示()
    {
        // 设备还在但打不开（被独占）：用户该做的是关掉占用程序，不是去找麦克风。
        var source = new FailingSource(failuresBeforeSuccess: int.MaxValue, missing: false);
        var ingress = new RecordingIngress();
        var pump = new AudioPump(source.AsCapture(), new SilentSegmenter(), ingress);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2.4));
        await pump.RunAsync(stop.Token);

        var warnings = ingress.Events.OfType<WarningRaisedEvent>().ToArray();
        Assert.AreEqual(1, warnings.Length);
        Assert.AreEqual(AudioWarnings.DeviceOpenFailed, warnings[0].Text);
    }

    private sealed class FailingSource : IAudioSource
    {
        private readonly int _failuresBeforeSuccess;
        private readonly bool _missing;
        private int _attempts;

        public FailingSource(int failuresBeforeSuccess, bool missing = true)
        {
            _failuresBeforeSuccess = failuresBeforeSuccess;
            _missing = missing;
        }

        public bool IsRunning => false;

        public string? ActiveDeviceId => null;

        public IReadOnlyList<AudioDevice> EnumerateDevices() => [];

        public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct)
        {
            var attempt = Interlocked.Increment(ref _attempts);
            if (attempt <= _failuresBeforeSuccess)
            {
                throw _missing
                    ? new AudioDeviceUnavailableException("系统没有默认录音设备。", new InvalidOperationException("0x80070490"))
                    : new InvalidOperationException("设备被独占。");
            }

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public AudioCapture AsCapture() => new(this, new Domain.Logic.AudioBlockQueue(4));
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

    private sealed class RecordingIngress : IPipelineEventIngress
    {
        private readonly List<PipelineEvent> _events = [];

        public IReadOnlyList<PipelineEvent> Events
        {
            get
            {
                lock (_events)
                    return _events.ToArray();
            }
        }

        public bool TryPost(PipelineEvent pipelineEvent)
        {
            lock (_events)
                _events.Add(pipelineEvent);
            return true;
        }
    }
}
