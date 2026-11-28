using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>把采集侧事件写入 <see cref="PipelineChannel"/>。只使用非阻塞写入。</summary>
public sealed class PipelineEventIngress(PipelineChannel channel) : IPipelineEventIngress
{
    public bool TryPost(PipelineEvent pipelineEvent)
    {
        ArgumentNullException.ThrowIfNull(pipelineEvent);
        return channel.TryWrite(pipelineEvent);
    }
}
