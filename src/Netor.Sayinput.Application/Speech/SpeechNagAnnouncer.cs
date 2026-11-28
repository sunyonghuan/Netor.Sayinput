using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Application.Speech;

/// <summary>把催办句子放进播报队列。不在这里合成，也不阻塞到点回调。</summary>
public sealed class SpeechNagAnnouncer(ISpeechService speech) : INagAnnouncer
{
    public void Announce(string phrase)
    {
        if (!string.IsNullOrWhiteSpace(phrase))
            speech.Enqueue(phrase, CuePriority.High);
    }
}
