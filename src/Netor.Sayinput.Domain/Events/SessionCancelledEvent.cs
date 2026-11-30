using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

/// <summary>用户在语音过程中主动终止当前会话，不整理、不回填。</summary>
public sealed record SessionCancelledEvent(string Reason) : PipelineEvent
{
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) =>
        snapshot with { IsSpeaking = false };
}
