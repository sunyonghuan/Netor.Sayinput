using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 单写者单读者有界队列。写满时丢最旧，不阻塞调用方（02 §6.2，容量默认 256）。
/// </summary>
public sealed class AudioBlockQueue : IAudioBlockQueue
{
    private readonly AudioBlock[] _slots;
    private readonly object _gate = new();
    private int _head;
    private int _count;
    private long _dropped;

    public AudioBlockQueue(int capacity)
    {
        if (capacity < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity), "音频队列容量必须大于 0。");

        _slots = new AudioBlock[capacity];
    }

    public int Capacity => _slots.Length;

    public int Count
    {
        get
        {
            lock (_gate)
                return _count;
        }
    }

    public long DroppedCount
    {
        get
        {
            lock (_gate)
                return _dropped;
        }
    }

    public bool TryWrite(AudioBlock block)
    {
        lock (_gate)
        {
            var dropped = _count == _slots.Length;
            if (dropped)
            {
                _head = (_head + 1) % _slots.Length;
                _count--;
                _dropped++;
            }

            var tail = (_head + _count) % _slots.Length;
            _slots[tail] = block;
            _count++;
            return dropped;
        }
    }

    public bool TryRead(out AudioBlock block)
    {
        lock (_gate)
        {
            if (_count == 0)
            {
                block = default;
                return false;
            }

            block = _slots[_head];
            _slots[_head] = default;
            _head = (_head + 1) % _slots.Length;
            _count--;
            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_slots);
            _head = 0;
            _count = 0;
        }
    }
}
