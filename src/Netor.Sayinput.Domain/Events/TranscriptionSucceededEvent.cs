using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record TranscriptionSucceededEvent(TranscriptionResult Result, AudioSegment Segment) : PipelineEvent;
