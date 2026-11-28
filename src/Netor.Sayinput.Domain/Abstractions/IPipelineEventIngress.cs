using Netor.Sayinput.Domain.Events;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 采集线程向主循环投递事件。实现不得阻塞；通道满时返回 false。
/// </summary>
public interface IPipelineEventIngress
{
    bool TryPost(PipelineEvent pipelineEvent);
}
