using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record InjectFailedEvent(InjectResult Result, string RequestId) : PipelineEvent;
