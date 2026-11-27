namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 预录环形缓冲。只保留按下前最近一段音频，不参与切句（03 §8.3、04 §2.2）。
/// </summary>
public interface IPrerollBuffer
{
    /// <summary>写入一块。超过容量时丢掉最旧样本。</summary>
    void Write(ReadOnlySpan<float> block);

    /// <summary>按时间顺序复制当前内容。之后的写入不会改到这份副本。</summary>
    ReadOnlyMemory<float> Snapshot();

    /// <summary>清空已保留的样本。</summary>
    void Clear();
}
