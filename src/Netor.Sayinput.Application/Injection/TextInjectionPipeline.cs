using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Application.Injection;

/// <summary>完成注入后将其终态及警告写入业务事件管道。</summary>
public sealed class TextInjectionPipeline(
    TextInjectionCoordinator coordinator,
    InjectionEventPublisher publisher)
{
    /// <summary>
    /// 执行一次请求并投递结果。请求取消令牌控制输入动作；发布令牌属于管道生命周期。
    /// </summary>
    public async Task<InjectionExecution> ExecuteAsync(
        string text,
        InjectOptions options,
        bool allowCopyFallback,
        CancellationToken requestCancellation,
        CancellationToken pipelineCancellation)
    {
        var execution = await coordinator.ExecuteAsync(
            text,
            options,
            allowCopyFallback,
            requestCancellation).ConfigureAwait(false);

        await publisher.PublishAsync(text, execution, pipelineCancellation).ConfigureAwait(false);
        return execution;
    }
}
