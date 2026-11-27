using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>VAD 切句器。实现不持有线程，由队列消费方驱动（04 §2.2、03 §8.2）。</summary>
public interface ISpeechSegmenter : IDisposable
{
    /// <summary>喂一块音频，返回本块是否切出新段（0 或 1 段）。</summary>
    AudioSegment? Accept(ReadOnlySpan<float> block, int sampleRate);

    /// <summary>强制切出残余段（松手/丢弃前调用）。</summary>
    AudioSegment? Flush(int sampleRate);

    /// <summary>丢弃当前累积段。</summary>
    void Reset();

    /// <summary>本次累积段中是否已检测到语音。</summary>
    bool HasSpeech { get; }
}
