namespace Netor.Sayinput.Domain.Models;

public sealed record PolishResult
{
    public required string Text { get; init; }
    public double? Confidence { get; init; }
    public required PolishMode Mode { get; init; }
    public double ElapsedMs { get; init; }
    public bool FellBackToOriginal { get; init; }
}
