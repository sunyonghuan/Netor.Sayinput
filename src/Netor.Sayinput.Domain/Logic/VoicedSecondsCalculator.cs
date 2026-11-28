namespace Netor.Sayinput.Domain.Logic;

/// <summary>按 20ms 帧统计有效出声时长（04 §5.2）。等于阈值的帧不算。</summary>
public static class VoicedSecondsCalculator
{
    public const double FrameSeconds = 0.02;

    public static double Calculate(
        ReadOnlySpan<float> samples,
        int sampleRate,
        double configuredMinRms,
        double silenceRms)
    {
        if (samples.IsEmpty || sampleRate < 1)
        {
            return 0;
        }

        var frame = Math.Max(1, (int)Math.Round(sampleRate * FrameSeconds, MidpointRounding.AwayFromZero));
        var threshold = Math.Max(configuredMinRms, silenceRms * 2.5);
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
            {
                voiced++;
            }
        }

        return voiced * FrameSeconds;
    }
}
