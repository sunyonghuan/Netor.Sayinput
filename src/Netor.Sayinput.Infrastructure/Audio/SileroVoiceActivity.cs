using SherpaOnnx;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// Silero v5 概率接缝。模型文件存在时由工厂创建；加载失败直接抛出，不改走 RMS。
/// Evaluate 只喂已打开的检测器，不再读盘。
/// </summary>
internal sealed class SileroVoiceActivity : IVoiceActivityProbability, IDisposable
{
    private readonly VoiceActivityDetector _detector;
    private readonly object _gate = new();
    private readonly List<float> _pending = [];
    private readonly int _window;
    private int _disposed;

    private SileroVoiceActivity(VoiceActivityDetector detector, int window)
    {
        _detector = detector;
        _window = window;
    }

    public static SileroVoiceActivity Create(string modelPath, float threshold, int sampleRate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        var rate = sampleRate < 8000 ? 16000 : sampleRate;
        var silero = new SileroVadModelConfig
        {
            Model = modelPath,
            Threshold = threshold,
            WindowSize = rate >= 16000 ? 512 : 256,
            MinSilenceDuration = 0.5f,
            MinSpeechDuration = 0.15f,
            MaxSpeechDuration = 20f,
        };
        var config = new VadModelConfig
        {
            SampleRate = rate,
            NumThreads = 1,
            Provider = "cpu",
            Debug = 0,
            SileroVad = silero,
        };
        var detector = new VoiceActivityDetector(config, 30);
        return new SileroVoiceActivity(detector, silero.WindowSize);
    }

    public float Evaluate(ReadOnlySpan<float> block, int sampleRate)
    {
        _ = sampleRate;
        if (Volatile.Read(ref _disposed) != 0 || block.IsEmpty)
        {
            return 0;
        }

        lock (_gate)
        {
            foreach (var sample in block)
            {
                _pending.Add(sample);
            }

            var speech = false;
            while (_pending.Count >= _window)
            {
                var window = new float[_window];
                _pending.CopyTo(0, window, 0, _window);
                _pending.RemoveRange(0, _window);
                _detector.AcceptWaveform(window);
                speech |= _detector.IsSpeechDetected();
                while (!_detector.IsEmpty())
                {
                    _detector.Pop();
                }
            }

            return speech ? 1f : 0f;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_gate)
        {
            _detector.Dispose();
            _pending.Clear();
        }
    }
}
