namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 短句补静音。转写模型对极短音频不给任何文本 token，直接吐空串，
/// 表现成「转写结果为空」的引擎故障，实际只是这一段没被模型接住。
/// <para>
/// 实测（Qwen3-ASR-1.7B IQ4_NL + Vulkan，<c>--replay-wav</c> 真实链路，同一段 0.3 秒语音）：
/// </para>
/// <list type="bullet">
/// <item>只把总长补到 0.6 / 1.0 / 1.2 秒，不给前置静音：仍然空结果。</item>
/// <item>前置 20 / 40 / 100 / 200 / 300 毫秒静音，总长只有 0.32 秒：正常出字。</item>
/// </list>
/// <para>
/// 也就是说门槛不在「够不够长」，而在「开头有没有静音」：语音贴着第 0 个采样点开始时，
/// 模型拿不到起始边界。所以两端都要补：头部给一小段静音做锚点，尾部留一点收尾。
/// </para>
/// </summary>
public static class SpeechPadding
{
    /// <summary>顶部锚点静音（秒）。实测 20 毫秒已生效，取 100 毫秒留余量。</summary>
    public const double HeadSilenceSeconds = 0.1;

    /// <summary>尾部收尾静音（秒）。语音贴着终点结束时同样容易空结果。</summary>
    public const double TailSilenceSeconds = 0.1;

    /// <summary>总长下限（秒）。低于它时按差值补到该长度。</summary>
    public const double MinTranscribeSeconds = 0.6;

    /// <summary>
    /// 短音频补成「前置静音 + 原样本 + 尾部静音」，总长不低于 <see cref="MinTranscribeSeconds"/>；
    /// 已达下限或为空时原样返回，不做拷贝。
    /// </summary>
    public static ReadOnlyMemory<float> PadForTranscription(
        ReadOnlyMemory<float> samples,
        int sampleRate,
        double headSeconds = HeadSilenceSeconds,
        double tailSeconds = TailSilenceSeconds,
        double minimumSeconds = MinTranscribeSeconds)
    {
        if (samples.Length == 0 || sampleRate < 1)
        {
            return samples;
        }

        var minimum = Samples(sampleRate, minimumSeconds);
        if (samples.Length >= minimum)
        {
            return samples;
        }

        var head = Samples(sampleRate, headSeconds);
        var tail = Samples(sampleRate, tailSeconds);
        var total = Math.Max(minimum, samples.Length + head + tail);
        var buffer = new float[total];
        samples.Span.CopyTo(buffer.AsSpan(head));
        return buffer;
    }

    private static int Samples(int sampleRate, double seconds) =>
        seconds <= 0 ? 0 : (int)Math.Round(sampleRate * seconds, MidpointRounding.AwayFromZero);
}
