using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

/// <param name="Error">原因码：<c>DropReason</c> 的名字，或异常类型名。</param>
/// <param name="Detail">可选补充说明（异常消息 / 供应商原文），用于面板提示与排查。</param>
public sealed record TranscriptionFailedEvent(string Error, string? Detail = null) : PipelineEvent
{
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) =>
        snapshot with { TranscriptionFailure = Error, TranscriptionFailureDetail = Detail };
}
