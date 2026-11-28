using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 从有界队列取块并切句。门控关闭时丢掉块，避免待唤醒音频进入识别。
/// </summary>
public sealed class AudioPump
{
    private readonly AudioCapture _capture;
    private readonly ISpeechSegmenter _segmenter;
    private readonly IPipelineEventIngress _events;

    public AudioPump(AudioCapture capture, ISpeechSegmenter segmenter, IPipelineEventIngress events)
    {
        _capture = capture;
        _segmenter = segmenter;
        _events = events;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!_capture.Queue.TryRead(out var block))
                {
                    await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (!_capture.PttGate || block.Samples.IsEmpty)
                {
                    continue;
                }

                var segment = _segmenter.Accept(block.Samples.Span, block.SampleRate);
                if (segment is not null)
                {
                    _events.TryPost(new SegmentReadyEvent(segment));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}
