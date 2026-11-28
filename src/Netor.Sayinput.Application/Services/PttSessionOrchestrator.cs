using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Services;

/// <summary>按住说话的看门狗与松开前收尾。不直接改状态（04 §3.6）。</summary>
public interface IPttSessionOrchestrator
{
    bool IsActive { get; }

    /// <summary>开始一次会话。重复调用返回 false，且不重置计时。</summary>
    bool TryStart();

    /// <summary>关闸、等待尾音、冲掉残余段，再投递松开事件。</summary>
    Task StopAsync(CancellationToken ct);
}

public sealed class PttSessionOrchestrator : IPttSessionOrchestrator
{
    private readonly AppOptions _options;
    private readonly PipelineChannel _channel;
    private readonly IAudioCapture _capture;
    private readonly ISpeechSegmenter _segmenter;
    private readonly object _gate = new();
    private CancellationTokenSource? _watch;
    private DateTimeOffset _startedAt;
    private int _active;

    public PttSessionOrchestrator(
        AppOptions options,
        PipelineChannel channel,
        IAudioCapture capture,
        ISpeechSegmenter segmenter)
    {
        _options = options;
        _channel = channel;
        _capture = capture;
        _segmenter = segmenter;
    }

    public bool IsActive => Volatile.Read(ref _active) != 0;

    public bool TryStart()
    {
        lock (_gate)
        {
            if (_active != 0)
            {
                return false;
            }

            _active = 1;
            _startedAt = DateTimeOffset.UtcNow;
            _watch?.Cancel();
            _watch = new CancellationTokenSource();
            var token = _watch.Token;
            _ = Task.Run(() => WatchAsync(token));
            return true;
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _active, 0) == 0)
        {
            return;
        }

        lock (_gate)
        {
            _watch?.Cancel();
        }

        _capture.PttGate = false;
        var grace = TimeSpan.FromMilliseconds(Math.Max(0, _options.Ptt.ReleaseGraceMs));
        if (grace > TimeSpan.Zero)
        {
            await Task.Delay(grace, ct).ConfigureAwait(false);
        }

        var tail = _segmenter.Flush(_options.Audio.SampleRate);
        if (tail is not null)
        {
            _channel.TryWrite(new SegmentReadyEvent(tail));
        }

        var held = Math.Max(0, (DateTimeOffset.UtcNow - _startedAt).TotalSeconds);
        _channel.TryWrite(new PttReleasedEvent(held));
    }

    private async Task WatchAsync(CancellationToken ct)
    {
        var limit = TimeSpan.FromSeconds(Math.Max(1, _options.Ptt.MaxTalkSeconds));
        try
        {
            while (!ct.IsCancellationRequested && IsActive)
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
                if (DateTimeOffset.UtcNow - _startedAt < limit)
                {
                    continue;
                }

                await StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
