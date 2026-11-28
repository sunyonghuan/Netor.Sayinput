using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>把模型原文收成整理结果，并应用空串与长度回退。</summary>
internal static class PolishResponses
{
    public static PolishResult Original(string text, PolishMode mode) => new()
    {
        Text = text,
        Mode = mode,
        Confidence = null,
        ElapsedMs = 0,
        FellBackToOriginal = false,
    };

    public static PolishResult FromModel(
        string original,
        string modelText,
        PolishMode mode,
        double? confidence,
        double elapsedMs,
        PolishOptions options)
    {
        var polished = modelText.Trim();
        var fallBack = PolishGuard.ShouldFallBack(original, polished, options.GuardMinLength, options.GuardRatio);
        return new PolishResult
        {
            Text = fallBack ? original : polished,
            Mode = mode,
            Confidence = confidence,
            ElapsedMs = elapsedMs,
            FellBackToOriginal = fallBack,
        };
    }
}
