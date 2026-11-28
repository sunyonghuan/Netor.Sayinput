namespace Netor.Sayinput.Domain.Logic;

/// <summary>片段峰值。低于配置阈值时视为背景噪声。</summary>
public static class AudioPeak
{
    public static float MaxAbs(ReadOnlySpan<float> samples)
    {
        float peak = 0;
        foreach (var sample in samples)
        {
            var abs = MathF.Abs(sample);
            if (abs > peak)
            {
                peak = abs;
            }
        }

        return peak;
    }
}
