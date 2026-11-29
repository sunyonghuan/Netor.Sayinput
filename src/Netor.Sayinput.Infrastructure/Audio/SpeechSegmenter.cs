using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 切句状态机。概率来自内部接缝，本类不加载 Silero、不写日志、不做 I/O。
/// 每次 <see cref="Accept"/> 最多返回一段；静音切句和最大时长同时成立时也只封存一段。
/// </summary>
public sealed class SpeechSegmenter : ISpeechSegmenter
{
    private readonly AudioOptions _audio;
    private readonly PttOptions _ptt;
    private readonly IVoiceActivityProbability _probability;
    private readonly List<float> _samples = [];
    private readonly List<float> _gap = [];
    private PrerollRingBuffer? _onset;
    private int _rate;
    private int _silenceSamples;
    private bool _inSpeech;
    private bool _disposed;

    internal SpeechSegmenter(AudioOptions audio, PttOptions ptt, IVoiceActivityProbability probability)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(ptt);
        ArgumentNullException.ThrowIfNull(probability);
        _audio = audio;
        _ptt = ptt;
        _probability = probability;
    }

    /// <summary>当前累积里已经出现过超过阈值的语音块。</summary>
    public bool HasSpeech => !_disposed && _inSpeech;

    /// <summary>喂入一块。空块不取概率；保留有界起声预录。</summary>
    public AudioSegment? Accept(ReadOnlySpan<float> block, int sampleRate)
    {
        ThrowIfDisposed();
        EnsureRate(sampleRate);
        if (block.IsEmpty)
            return null;

        var speech = _probability.Evaluate(block, sampleRate) > _audio.VadThreshold;
        return speech ? OnSpeech(block, sampleRate) : OnSilence(block, sampleRate);
    }

    /// <summary>松手时封存残余语音，不等待尾部静音，丢弃规则与自然切句相同。</summary>
    public AudioSegment? Flush(int sampleRate)
    {
        ThrowIfDisposed();
        EnsureRate(sampleRate);
        if (!_inSpeech || _samples.Count == 0)
        {
            ClearSpeech();
            return null;
        }

        _gap.Clear();
        _silenceSamples = 0;
        var maxSamples = SpeechSegmentMath.SecondsToSamples(_audio.MaxSegmentSeconds, sampleRate);
        if (maxSamples > 0 && _samples.Count > maxSamples)
            return Emit(maxSamples, sampleRate, keepRemainder: true);

        return Emit(_samples.Count, sampleRate, keepRemainder: false);
    }

    /// <summary>清空累积，并把 <see cref="HasSpeech"/> 置回 false。</summary>
    public void Reset()
    {
        ThrowIfDisposed();
        ClearSpeech();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        ClearSpeech();
        _disposed = true;
        if (_probability is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private AudioSegment? OnSpeech(ReadOnlySpan<float> block, int sampleRate)
    {
        // 未达静音阈值的短暂停顿仍属于本句，语音恢复时并回。
        if (_inSpeech && _gap.Count > 0)
        {
            Add(_samples, CollectionsMarshal.AsSpan(_gap));
            _gap.Clear();
        }

        if (!_inSpeech && _onset is not null)
        {
            Add(_samples, _onset.Snapshot().Span);
            _onset.Clear();
        }

        _inSpeech = true;
        _silenceSamples = 0;
        Add(_samples, block);

        var maxSamples = SpeechSegmentMath.SecondsToSamples(_audio.MaxSegmentSeconds, sampleRate);
        if (maxSamples < 1 || _samples.Count < maxSamples)
            return null;

        return Emit(maxSamples, sampleRate, keepRemainder: _samples.Count > maxSamples);
    }

    private AudioSegment? OnSilence(ReadOnlySpan<float> block, int sampleRate)
    {
        if (!_inSpeech)
        {
            _onset ??= new PrerollRingBuffer(PrerollRingBuffer.SampleCapacity(sampleRate, Math.Max(0, _ptt.PrerollMs)));
            _onset.Write(block);
            return null;
        }

        Add(_gap, block);
        _silenceSamples += block.Length;
        var silenceDue = _silenceSamples >= SpeechSegmentMath.SecondsToSamples(_audio.SilenceSeconds, sampleRate);
        var maxSamples = SpeechSegmentMath.SecondsToSamples(_audio.MaxSegmentSeconds, sampleRate);
        var maxDue = maxSamples > 0 && _samples.Count >= maxSamples;
        if (!silenceDue && !maxDue)
            return null;

        // 两个条件在同一块上同时成立时只封存一段，不把剩余样本再切一次。
        _gap.Clear();
        _silenceSamples = 0;
        var keepRemainder = maxSamples > 0 && _samples.Count > maxSamples;
        var take = keepRemainder ? maxSamples : _samples.Count;
        return Emit(take, sampleRate, keepRemainder);
    }

    private AudioSegment? Emit(int count, int sampleRate, bool keepRemainder)
    {
        if (count <= 0 || _samples.Count == 0)
        {
            if (!keepRemainder)
                ClearSpeech();
            return null;
        }

        count = Math.Min(count, _samples.Count);
        var taken = new float[count];
        _samples.CopyTo(0, taken, 0, count);
        _samples.RemoveRange(0, count);
        if (keepRemainder)
            _inSpeech = _samples.Count > 0;
        else
            ClearSpeech();

        if (!SpeechSegmentMath.TryAccept(taken, sampleRate, _audio, _ptt, out var voiced))
            return null;

        return new AudioSegment
        {
            Samples = taken,
            SampleRate = sampleRate,
            CapturedAt = DateTimeOffset.UtcNow,
            VoicedSeconds = voiced,
        };
    }

    private void EnsureRate(int sampleRate)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "采样率必须大于 0。");

        if (_rate == 0)
            _rate = sampleRate;
        else if (_rate != sampleRate)
            throw new ArgumentException("同一次累积不能改变采样率。", nameof(sampleRate));
    }

    private void ClearSpeech()
    {
        _samples.Clear();
        _gap.Clear();
        _silenceSamples = 0;
        _onset = null;
        _rate = 0;
        _inSpeech = false;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private static void Add(List<float> target, ReadOnlySpan<float> block)
    {
        if (block.IsEmpty)
            return;

        var offset = target.Count;
        target.EnsureCapacity(offset + block.Length);
        CollectionsMarshal.SetCount(target, offset + block.Length);
        block.CopyTo(CollectionsMarshal.AsSpan(target)[offset..]);
    }
}

/// <summary>切句用的时长、有效出声和峰值判断（04 §5.2）。</summary>
internal static class SpeechSegmentMath
{
    internal static int SecondsToSamples(double seconds, int sampleRate)
    {
        if (seconds <= 0 || sampleRate <= 0)
            return 0;

        var samples = seconds * sampleRate;
        if (samples >= int.MaxValue)
            return int.MaxValue;

        return (int)Math.Round(samples, MidpointRounding.AwayFromZero);
    }

    internal static bool TryAccept(
        ReadOnlySpan<float> samples,
        int sampleRate,
        AudioOptions audio,
        PttOptions ptt,
        out double voicedSeconds)
    {
        voicedSeconds = 0;
        if (samples.Length < SecondsToSamples(audio.MinSegmentSeconds, sampleRate))
            return false;

        voicedSeconds = VoicedSeconds(samples, sampleRate, ptt.MinRms, audio.SilenceRms);
        if (voicedSeconds + 1e-6 < ptt.MinVoicedSeconds)
            return false;

        return Peak(samples) >= audio.MinSpeechPeak;
    }

    internal static double VoicedSeconds(ReadOnlySpan<float> samples, int sampleRate, double minRms, double silenceRms)
    {
        var frame = Math.Max(1, (int)Math.Round(sampleRate * 0.02, MidpointRounding.AwayFromZero));
        var threshold = Math.Max(minRms, silenceRms * 2.5);
        var frames = samples.Length / frame;
        var voiced = 0;
        for (var i = 0; i < frames; i++)
        {
            double sum = 0;
            var start = i * frame;
            for (var j = 0; j < frame; j++)
            {
                var sample = samples[start + j];
                sum += sample * sample;
            }

            if (Math.Sqrt(sum / frame) > threshold)
                voiced++;
        }

        return voiced * 0.02;
    }

    private static float Peak(ReadOnlySpan<float> samples)
    {
        float peak = 0;
        foreach (var sample in samples)
        {
            var abs = MathF.Abs(sample);
            if (abs > peak)
                peak = abs;
        }

        return peak;
    }
}
