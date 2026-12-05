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

    /// <summary>引擎跑完但没有文本：这句没听到可识别的话。不是故障，面板不该报「引擎出错」。</summary>
    NoSpeech,
    NoValidChars,
    JapaneseOrKorean,
    LowConfidence,
    EngineError,
}