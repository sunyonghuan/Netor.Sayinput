namespace Netor.Sayinput.Domain.Abstractions;

public sealed record Reminder
{
    public required Guid Id { get; init; }
    public required string Text { get; init; }
    public required DateTimeOffset FireAt { get; init; }
    public bool IsAcknowledged { get; init; }
    public int NagIntervalSeconds { get; init; } = 60;
    public int NagCount { get; init; }
}
