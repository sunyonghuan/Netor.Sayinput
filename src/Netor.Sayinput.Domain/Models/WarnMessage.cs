namespace Netor.Sayinput.Domain.Models;

public sealed record WarnMessage(string Text, DateTimeOffset ExpiresAt);
