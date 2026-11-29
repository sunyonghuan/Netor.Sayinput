using Netor.Sayinput.Application.Injection;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>将注入执行结果串行写为单个终态及其后续警告。</summary>
public sealed class InjectionEventPublisher(PipelineChannel pipeline)
{
    private readonly SemaphoreSlim _publishGate = new(1, 1);

    public async Task PublishAsync(
        string text,
        InjectionExecution execution,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(execution);
        var terminal = MapTerminalEvent(text, execution);

        await _publishGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await pipeline.WriteAsync(terminal, ct).ConfigureAwait(false);

            foreach (var warning in execution.Warnings)
            {
                await pipeline.WriteAsync(
                    new WarningRaisedEvent(warning, TimeSpan.FromSeconds(5), execution.RequestId),
                    ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _publishGate.Release();
        }
    }

    internal static PipelineEvent MapTerminalEvent(string text, InjectionExecution execution)
    {
        var result = execution.Result;
        if (result.IsSuccess)
        {
            return new InjectSucceededEvent(execution.RequestId);
        }

        if (result.Outcome == InjectOutcome.CopiedForManualPaste && result.Delivery == InjectDeliveryState.NotDispatched)
        {
            return execution.CopyOnly ? new InjectSucceededEvent(execution.RequestId)
                : new InjectCopiedForManualPasteEvent(text, execution.RequestId, execution.FailureCause ?? InjectOutcome.SendInputFailed);
        }

        return new InjectFailedEvent(result, execution.RequestId);
    }
}
