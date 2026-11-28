using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>有界按键队列。满时丢掉新边沿，回调侧不等待消费者。</summary>
internal sealed class KeyEdgeQueue
{
    private readonly KeyEdge[] _slots = new KeyEdge[256];
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _signal = new(false);
    private int _head;
    private int _tail;
    private int _count;
    private int _dropped;

    public int Dropped
    {
        get
        {
            lock (_gate)
            {
                return _dropped;
            }
        }
    }

    public bool TryWrite(KeyEdge edge)
    {
        lock (_gate)
        {
            if (_count == _slots.Length)
            {
                _dropped++;
                return false;
            }

            _slots[_tail] = edge;
            _tail = (_tail + 1) % _slots.Length;
            _count++;
            _signal.Set();
            return true;
        }
    }

    public bool TryRead(out KeyEdge edge)
    {
        lock (_gate)
        {
            if (_count == 0)
            {
                edge = default;
                return false;
            }

            edge = _slots[_head];
            _head = (_head + 1) % _slots.Length;
            _count--;
            if (_count == 0)
            {
                _signal.Reset();
            }

            return true;
        }
    }

    public void Wait(TimeSpan timeout, CancellationToken cancellationToken) =>
        _signal.Wait(timeout, cancellationToken);
}
