using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>转写管线的两种终态（04 §3.4）。</summary>
public abstract record TranscriptionOutcome
{
    public sealed record Success(TranscriptionResult Result) : TranscriptionOutcome;

    public sealed record Dropped(DropReason Reason, string? Detail) : TranscriptionOutcome;
}

public enum DropReason
{
    LowPeak,
    NoValidChars,
    JapaneseOrKorean,
    LowConfidence,
    EngineError,
}
