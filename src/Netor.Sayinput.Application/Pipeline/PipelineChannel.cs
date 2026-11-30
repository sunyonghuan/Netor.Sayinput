using System.Threading.Channels;
using Netor.Sayinput.Domain.Events;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>容量 1024、满时等待的多生产者单消费者事件通道。</summary>
public sealed class PipelineChannel
{
    private readonly object _operationGate = new();
    private CancellationTokenSource? _activeOperation;
    private readonly Channel<PipelineEvent> _channel =
        Channel.CreateBounded<PipelineEvent>(new BoundedChannelOptions(1024)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });

    public ChannelReader<PipelineEvent> Reader => _channel.Reader;

    public CancellationTokenSource BeginOperation(CancellationToken hostCancellation)
    {
        var operation = CancellationTokenSource.CreateLinkedTokenSource(hostCancellation);
        lock (_operationGate)
        {
            _activeOperation?.Dispose();
            _activeOperation = operation;
        }

        return operation;
    }

    public void EndOperation(CancellationTokenSource operation)
    {
        lock (_operationGate)
        {
            if (ReferenceEquals(_activeOperation, operation))
            {
                _activeOperation = null;
            }
        }

        operation.Dispose();
    }

    public void CancelActiveOperation()
    {
        lock (_operationGate)
        {
            _activeOperation?.Cancel();
        }
    }

    public bool TryComplete(Exception? error = null) => _channel.Writer.TryComplete(error);

    /// <summary>非阻塞写入。通道满或已关闭时返回 false，供采集回调使用。</summary>
    public bool TryWrite(PipelineEvent pipelineEvent)
    {
        ArgumentNullException.ThrowIfNull(pipelineEvent);
        if (pipelineEvent is SessionCancelledEvent or IdleTimeoutEvent)
        {
            CancelActiveOperation();
        }

        return _channel.Writer.TryWrite(pipelineEvent);
    }

    public ValueTask WriteAsync(PipelineEvent pipelineEvent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pipelineEvent);
        return _channel.Writer.WriteAsync(pipelineEvent, ct);
    }
}
