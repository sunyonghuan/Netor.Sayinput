using Microsoft.Extensions.DependencyInjection;
using Netor.Sayinput.Desktop.Composition;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 切句状态机单测。概率用替身，不读取 onnx，不覆盖 TC-AUD-06。
/// </summary>
[TestClass]
public sealed class SpeechSegmenterTests
{
    [TestMethod]
    public void LongPauseBeforeOnset_PreservesWeakFirstSamples()
    {
        var activity = new FixedVoiceActivity();
        using var segmenter = Create(activity);
        Feed(segmenter, activity, 5, 0, 0);
        Feed(segmenter, activity, 0.2, 0.03f, 0);
        Feed(segmenter, activity, 0.5, 0.2f, 1);
        var segment = segmenter.Flush(16_000);
        Assert.IsNotNull(segment);
        Assert.AreEqual(12800, segment.Samples.Length);
        Assert.AreEqual(0.03f, segment.Samples.Span[1600]);
        Assert.AreEqual(0.2f, segment.Samples.Span[4800]);
    }

    [TestMethod]
    public void Accept_OneSecondOfSilence_EmitsNothing()
    {
        var activity = new FixedVoiceActivity();
        using var segmenter = Create(activity);

        var emitted = Feed(segmenter, activity, seconds: 1, amplitude: 0, probability: 0);

        Assert.HasCount(0, emitted);
        Assert.IsFalse(segmenter.HasSpeech);
        Assert.IsNull(segmenter.Flush(16_000));
    }

    [TestMethod]
    public void Accept_WhenProbabilityEqualsThreshold_DoesNotStartSpeech()
    {
        var activity = new FixedVoiceActivity();
        using var segmenter = Create(activity);

        var emitted = Feed(segmenter, activity, seconds: 1, amplitude: 0.2f, probability: 0.25f);

        Assert.HasCount(0, emitted);
        Assert.IsFalse(segmenter.HasSpeech);
    }

    [TestMethod]
    public void Accept_SpeechThenSilence_EmitsOneSpeechSegment()
    {
        var activity = new FixedVoiceActivity();
        using var segmenter = Create(activity);

        var speech = Feed(segmenter, activity, seconds: 0.5, amplitude: 0.2f, probability: 0.9f);
        Assert.HasCount(0, speech);
        Assert.IsTrue(segmenter.HasSpeech);

        var emitted = Feed(segmenter, activity, seconds: 1, amplitude: 0, probability: 0);

        var segment = Assert.ContainsSingle(emitted);
        Assert.AreEqual(0.5, segment.DurationSeconds, 1e-9);
        Assert.AreEqual(8_000, segment.Samples.Length);
        Assert.AreEqual(0.5, segment.VoicedSeconds, 1e-6);
        Assert.AreEqual(16_000, segment.SampleRate);
        Assert.IsFalse(segmenter.HasSpeech);
    }

    [TestMethod]
    public void Accept_TwentySecondsOfSpeech_CutsAtMaxSegment()
    {
        var activity = new FixedVoiceActivity();
        using var segmenter = Create(activity);

        var emitted = Feed(segmenter, activity, seconds: 20, amplitude: 0.2f, probability: 0.9f);

        var segment = Assert.ContainsSingle(emitted);
        Assert.AreEqual(15, segment.DurationSeconds, 1e-9);
        Assert.AreEqual(15 * 16_000, segment.Samples.Length);
        Assert.IsTrue(segmenter.HasSpeech);

        var tail = segmenter.Flush(16_000);
        Assert.IsNotNull(tail);
        Assert.AreEqual(5, tail.DurationSeconds, 1e-9);
        Assert.IsFalse(segmenter.HasSpeech);
    }

    [TestMethod]
    public void Accept_WhenOneBlockExceedsMax_ReturnsOnlyFirstSegment()
    {
        var activity = new FixedVoiceActivity { Probability = 0.9f };
        using var segmenter = Create(activity, maxSegmentSeconds: 0.5);
        var block = new float[16_000];
        Array.Fill(block, 0.2f);

        var segment = segmenter.Accept(block, 16_000);

        Assert.IsNotNull(segment);
        Assert.AreEqual(0.5, segment.DurationSeconds, 1e-9);
        Assert.IsTrue(segmenter.HasSpeech);
        Assert.AreEqual(1, activity.Calls);
    }

    [TestMethod]
    public void Accept_WhenSilenceAndMaxBothDue_ReturnsSingleSegment()
    {
        var activity = new FixedVoiceActivity { Probability = 0.9f };
        using var segmenter = Create(activity, maxSegmentSeconds: 0.4);
        var speech = new float[16_000];
        Array.Fill(speech, 0.2f);

        var first = segmenter.Accept(speech, 16_000);
        activity.Probability = 0;
        var second = segmenter.Accept(new float[8_000], 16_000);

        Assert.IsNotNull(first);
        Assert.IsNotNull(second);
        Assert.AreEqual(0.4, first.DurationSeconds, 1e-9);
        Assert.AreEqual(0.4, second.DurationSeconds, 1e-9);
        Assert.IsTrue(segmenter.HasSpeech);
        Assert.AreEqual(2, activity.Calls);
    }


    [TestMethod]
    public void Accept_ShortSpeech_DiscardsFragment()
    {
        var activity = new FixedVoiceActivity();
        using var segmenter = Create(activity, minSpeechPeak: 0, minVoicedSeconds: 0);

        Feed(segmenter, activity, seconds: 0.1, amplitude: 0.2f, probability: 0.9f);
        var emitted = Feed(segmenter, activity, seconds: 0.5, amplitude: 0, probability: 0);

        Assert.HasCount(0, emitted);
        Assert.IsFalse(segmenter.HasSpeech);
    }

    [TestMethod]
    public void Accept_LowPeakNoise_DiscardsSegment()
    {
        var activity = new FixedVoiceActivity();
        using var segmenter = Create(activity);

        Feed(segmenter, activity, seconds: 2, amplitude: 0.015f, probability: 0.9f);
        var emitted = Feed(segmenter, activity, seconds: 0.5, amplitude: 0.015f, probability: 0);

        Assert.HasCount(0, emitted);
        Assert.IsFalse(segmenter.HasSpeech);
    }

    [TestMethod]
    public void Flush_WithResidualSpeech_EmitsLastSegment()
    {
        var activity = new FixedVoiceActivity();
        using var segmenter = Create(activity);

        var during = Feed(segmenter, activity, seconds: 0.5, amplitude: 0.2f, probability: 0.9f);
        var segment = segmenter.Flush(16_000);

        Assert.HasCount(0, during);
        Assert.IsNotNull(segment);
        Assert.AreEqual(0.5, segment.DurationSeconds, 1e-9);
        Assert.AreEqual(0.5, segment.VoicedSeconds, 1e-6);
        Assert.IsFalse(segmenter.HasSpeech);
        Assert.IsNull(segmenter.Flush(16_000));
    }

    [TestMethod]
    public void Reset_ClearsAccumulation()
    {
        var activity = new FixedVoiceActivity();
        using var segmenter = Create(activity);

        Feed(segmenter, activity, seconds: 0.4, amplitude: 0.2f, probability: 0.9f);
        Feed(segmenter, activity, seconds: 0.2, amplitude: 0, probability: 0);
        Assert.IsTrue(segmenter.HasSpeech);

        segmenter.Reset();

        Assert.IsFalse(segmenter.HasSpeech);
        Assert.IsNull(segmenter.Flush(16_000));
        var trailing = Feed(segmenter, activity, seconds: 0.6, amplitude: 0.2f, probability: 0);
        Assert.HasCount(0, trailing);

        Feed(segmenter, activity, seconds: 0.5, amplitude: 0.2f, probability: 0.9f);
        var emitted = Feed(segmenter, activity, seconds: 0.5, amplitude: 0, probability: 0);
        Assert.HasCount(1, emitted);
    }

    [TestMethod]
    public void Accept_EmptyBlock_DoesNotReadProbability()
    {
        var activity = new FixedVoiceActivity { Probability = 0.9f };
        using var segmenter = Create(activity);

        Assert.IsNull(segmenter.Accept([], 16_000));
        Assert.AreEqual(0, activity.Calls);
    }

    [TestMethod]
    public void Accept_NonPositiveSampleRate_Throws()
    {
        var activity = new FixedVoiceActivity();
        using var segmenter = Create(activity);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => segmenter.Accept([0.2f], 0));
    }

    [TestMethod]
    public void Dispose_ThenAccept_Throws()
    {
        var segmenter = Create(new FixedVoiceActivity());
        segmenter.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => segmenter.Accept([0.2f], 16_000));
    }

    [TestMethod]
    public void CompositionRoot_RegistersSpeechSegmenter()
    {
        // 切句器已进组合根；模型缺失时降级 RMS，故只断言可解析与单例，不断言具体实现。
        var install = Path.Combine(Path.GetTempPath(), "sayinput-install-" + Guid.NewGuid().ToString("N"));
        var userData = Path.Combine(Path.GetTempPath(), "sayinput-userdata-" + Guid.NewGuid().ToString("N"));
        using var provider = (ServiceProvider)CompositionRoot.Build(new AppOptions(), install, userData);

        var segmenter = provider.GetService<ISpeechSegmenter>();
        Assert.IsNotNull(segmenter);
        Assert.AreSame(segmenter, provider.GetRequiredService<ISpeechSegmenter>());
    }

    private static SpeechSegmenter Create(
        FixedVoiceActivity activity,
        double? maxSegmentSeconds = null,
        double? minSpeechPeak = null,
        double? minVoicedSeconds = null)
    {
        var audio = new AudioOptions
        {
            MaxSegmentSeconds = maxSegmentSeconds ?? 15,
            MinSpeechPeak = minSpeechPeak ?? 0.02,
        };
        var ptt = new PttOptions
        {
            MinVoicedSeconds = minVoicedSeconds ?? 0.18,
        };
        return new SpeechSegmenter(audio, ptt, activity);
    }

    private static List<AudioSegment> Feed(
        SpeechSegmenter segmenter,
        FixedVoiceActivity activity,
        double seconds,
        float amplitude,
        float probability,
        int sampleRate = 16_000)
    {
        activity.Probability = probability;
        var frame = sampleRate / 50;
        var total = (int)Math.Round(seconds * sampleRate, MidpointRounding.AwayFromZero);
        var buffer = new float[frame];
        Array.Fill(buffer, amplitude);
        var emitted = new List<AudioSegment>();
        var left = total;
        while (left > 0)
        {
            var count = Math.Min(frame, left);
            var segment = segmenter.Accept(buffer.AsSpan(0, count), sampleRate);
            if (segment is not null)
                emitted.Add(segment);
            left -= count;
        }

        return emitted;
    }

    private sealed class FixedVoiceActivity : IVoiceActivityProbability
    {
        public float Probability { get; set; }

        public int Calls { get; private set; }

        public float Evaluate(ReadOnlySpan<float> block, int sampleRate)
        {
            Calls++;
            return Probability;
        }
    }
}
