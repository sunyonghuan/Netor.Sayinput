using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

/// <summary>所有跨线程业务事件的不可变基类。</summary>
public abstract record PipelineEvent
{
    public DateTimeOffset At { get; init; } = DateTimeOffset.Now;
    public virtual AppStateSnapshot Apply(AppStateSnapshot snapshot) => snapshot;
}
