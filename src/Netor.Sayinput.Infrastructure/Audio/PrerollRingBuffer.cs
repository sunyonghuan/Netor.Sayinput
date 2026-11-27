using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 固定容量的预录环形缓冲。只保留最新样本，快照是副本。
/// 不切句、不写日志、不做磁盘访问。
/// </summary>
public sealed class PrerollRingBuffer : IPrerollBuffer
{
    private readonly object _gate = new();
    private readonly float[] _samples;
    private readonly int _capacity;
    private int _head;
    private int _count;

    public PrerollRingBuffer(int capacitySamples)
    {
        if (capacitySamples < 0)
            throw new ArgumentOutOfRangeException(nameof(capacitySamples), "预录容量不能为负。");

        _capacity = capacitySamples;
        _samples = capacitySamples == 0 ? [] : new float[capacitySamples];
    }

    /// <summary>按采样率和毫秒换算样本数。不足 1 毫秒的零头舍去。</summary>
    public static int SampleCapacity(int sampleRate, int prerollMs)
    {
        if (sampleRate < 1)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "采样率必须大于 0。");
        if (prerollMs < 0)
            throw new ArgumentOutOfRangeException(nameof(prerollMs), "预录时长不能为负。");

        var samples = (long)sampleRate * prerollMs / 1000L;
        if (samples > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(prerollMs), "预录样本数超出范围。");

        return (int)samples;
    }

    public void Write(ReadOnlySpan<float> block)
    {
        if (block.IsEmpty || _capacity == 0)
            return;

        lock (_gate)
        {
            if (block.Length >= _capacity)
            {
                block[^_capacity..].CopyTo(_samples);
                _head = 0;
                _count = _capacity;
                return;
            }

            var overflow = _count + block.Length - _capacity;
            if (overflow > 0)
            {
                _head = (_head + overflow) % _capacity;
                _count -= overflow;
            }

            var tail = (_head + _count) % _capacity;
            var first = Math.Min(block.Length, _capacity - tail);
            block[..first].CopyTo(_samples.AsSpan(tail, first));
            if (block.Length > first)
                block[first..].CopyTo(_samples.AsSpan(0, block.Length - first));

            _count += block.Length;
        }
    }

    public ReadOnlyMemory<float> Snapshot()
    {
        lock (_gate)
        {
            if (_count == 0)
                return ReadOnlyMemory<float>.Empty;

            var copy = new float[_count];
            var first = Math.Min(_count, _capacity - _head);
            _samples.AsSpan(_head, first).CopyTo(copy);
            if (_count > first)
                _samples.AsSpan(0, _count - first).CopyTo(copy.AsSpan(first));

            return copy;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _head = 0;
            _count = 0;
        }
    }
}
