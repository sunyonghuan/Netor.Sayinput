namespace Netor.Sayinput.Domain.Models;

public sealed record TranscriptionResult
{
    public required string Text { get; init; }
    public double? Confidence { get; init; }
    public double ElapsedMs { get; init; }
}
