namespace Netor.Sayinput.Domain.Logic;

/// <summary>置信度阈值。无 logprob 或阈值关闭时放行（08 TC-CONF）。</summary>
public static class ConfidenceFilter
{
    public static bool Passes(double? confidence, double threshold)
    {
        if (threshold <= 0 || double.IsNaN(threshold))
        {
            return true;
        }

        if (confidence is null || double.IsNaN(confidence.Value))
        {
            return true;
        }

        return confidence.Value >= threshold;
    }
}
