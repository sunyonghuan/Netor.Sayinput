using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Application.Speech;

/// <summary>
/// 提示音缓存。相同键只留一份，满了丢掉最久没再用的（FR-WAKE-06、03 §13.1）。
/// </summary>
internal sealed class CueAudioCache
{
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<Slot>> _index = new(StringComparer.Ordinal);
    private readonly LinkedList<Slot> _order = new();
    private int _capacity;

    public CueAudioCache(int capacity) => _capacity = Clamp(capacity);

    public bool TryGet(string key, out SynthesizedAudio? audio)
    {
        lock (_gate)
        {
            if (!_index.TryGetValue(key, out var node))
            {
                audio = null;
                return false;
            }

            _order.Remove(node);
            _order.AddFirst(node);
            audio = node.Value.Audio;
            return true;
        }
    }

    public void Store(string key, SynthesizedAudio audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        lock (_gate)
        {
            if (_capacity <= 0)
                return;

            if (_index.TryGetValue(key, out var existing))
            {
                existing.Value = new Slot(key, audio);
                _order.Remove(existing);
                _order.AddFirst(existing);
            }
            else
            {
                var node = new LinkedListNode<Slot>(new Slot(key, audio));
                _order.AddFirst(node);
                _index.Add(key, node);
            }

            Trim();
        }
    }

    public void Resize(int capacity)
    {
        lock (_gate)
        {
            _capacity = Clamp(capacity);
            Trim();
        }
    }

    private void Trim()
    {
        while (_order.Count > _capacity && _order.Last is { } last)
        {
            _order.RemoveLast();
            _index.Remove(last.Value.Key);
        }
    }

    private static int Clamp(int capacity) => Math.Clamp(capacity, 0, 256);

    private readonly record struct Slot(string Key, SynthesizedAudio Audio);
}
