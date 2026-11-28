namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 催办要念的句子。这里只交出文本，不合成、不播放。
/// </summary>
public interface INagAnnouncer
{
    /// <summary>把一句放进播报队列。不得阻塞到点回调。</summary>
    void Announce(string phrase);
}
