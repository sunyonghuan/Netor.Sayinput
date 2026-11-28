namespace Netor.Sayinput.Domain.Logic;

/// <summary>由正文 token 的 logprob 计算置信度（04 §5.1）。</summary>
public static class TokenConfidence
{
    /// <summary>confidence = exp(平均 logprob)。没有样本时返回 null，调用方跳过阈值。</summary>
    public static double? FromLogprobs(IReadOnlyList<double> logprobs)
    {
        ArgumentNullException.ThrowIfNull(logprobs);
        if (logprobs.Count == 0)
        {
            return null;
        }

        double sum = 0;
        foreach (var logprob in logprobs)
        {
            sum += logprob;
        }

        var confidence = Math.Exp(sum / logprobs.Count);
        if (double.IsNaN(confidence) || double.IsInfinity(confidence))
        {
            return null;
        }

        return confidence;
    }
}
