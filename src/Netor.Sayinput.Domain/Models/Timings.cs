namespace Netor.Sayinput.Domain.Models;

public sealed record Timings(double? TranscribeMs, double? PolishMs, double? InjectMs, double? WarmupMs);
