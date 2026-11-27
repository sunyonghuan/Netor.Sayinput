using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>有界音频块队列。满时丢最旧并计数（FR-AUDIO-10、02 §6.2）。</summary>
public interface IAudioBlockQueue
{
    int Capacity { get; }

    int Count { get; }

    long DroppedCount { get; }

    /// <summary>写入一块。满时丢弃最旧块，返回本次是否发生丢弃。</summary>
    bool TryWrite(AudioBlock block);

    bool TryRead(out AudioBlock block);

    void Clear();
}
