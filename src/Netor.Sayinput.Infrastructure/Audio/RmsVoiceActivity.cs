namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 模型缺失时的块级语音判定。块 RMS 低于 <c>SilenceRms</c> 为静音，否则为语音。
/// 返回值不是 Silero 概率：语音为正无穷，静音为 0，这样仍大于有限的 <c>VadThreshold</c>。
/// 不写日志，不做 I/O。
/// </summary>
internal sealed class RmsVoiceActivity : IVoiceActivityProbability
{
    private readonly double _silenceRms;

    internal RmsVoiceActivity(double silenceRms) => _silenceRms = silenceRms;

    /// <summary>采样率不参与 RMS。空块视为静音。</summary>
    public float Evaluate(ReadOnlySpan<float> block, int sampleRate)
    {
        _ = sampleRate;
        if (block.IsEmpty)
            return 0f;

        double sum = 0;
        foreach (var sample in block)
            sum += (double)sample * sample;

        var rms = Math.Sqrt(sum / block.Length);
        return rms < _silenceRms ? 0f : float.PositiveInfinity;
    }
}
