namespace Netor.Sayinput.Domain.Models;

public sealed record AudioSegment
{
    public required ReadOnlyMemory<float> Samples { get; init; }
    public required int SampleRate { get; init; }
    public required DateTimeOffset CapturedAt { get; init; }
    public required double VoicedSeconds { get; init; }
    public double DurationSeconds => Samples.Length / (double)SampleRate;
}
