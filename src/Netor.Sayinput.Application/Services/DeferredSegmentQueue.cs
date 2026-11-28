using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Services;

/// <summary>忙碌态暂存的音频段。预热完成后由主循环重新投递。</summary>
public sealed class DeferredSegmentQueue
{
    private readonly Queue<AudioSegment> _items = new();
    private readonly object _gate = new();

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    public void Enqueue(AudioSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        lock (_gate)
        {
            _items.Enqueue(segment);
        }
    }

    public AudioSegment[] Drain()
    {
        lock (_gate)
        {
            if (_items.Count == 0)
            {
                return [];
            }

            var items = _items.ToArray();
            _items.Clear();
            return items;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
        }
    }
}
