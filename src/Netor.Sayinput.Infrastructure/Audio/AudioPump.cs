using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 从有界队列取块并切句。门控关闭时丢掉块，避免待唤醒音频进入识别。
/// 三条自愈约束（03 §8、§14、FR-AUDIO-09）：
/// 1. 单块切句异常只丢弃该块并复位切句器，泵本身不退出；
/// 2. 采集线程异常退出（设备失效、COM 报错）后由本循环判活并重启；
/// 3. 门控打开却长时间读不到块时，视为采集假死，重启一次。
/// 泵一旦退出就没有音频流入，界面会永久停在「正在说话…」。
/// </summary>
public sealed class AudioPump
{
    /// <summary>门控打开但这么久没有音频块，判定采集假死。</summary>
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromMilliseconds(10);

    private readonly AudioCapture _capture;
    private readonly ISpeechSegmenter _segmenter;
    private readonly IPipelineEventIngress _events;
    private readonly ILogger<AudioPump>? _logger;
    private readonly Stopwatch _sinceLastBlock = Stopwatch.StartNew();
    private readonly Stopwatch _sinceLastCheck = Stopwatch.StartNew();
    private long _reportedDrops;

    public AudioPump(AudioCapture capture, ISpeechSegmenter segmenter, IPipelineEventIngress events)
        : this(capture, segmenter, events, null)
    {
    }

    public AudioPump(
        AudioCapture capture,
        ISpeechSegmenter segmenter,
        IPipelineEventIngress events,
        ILogger<AudioPump>? logger)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(segmenter);
        ArgumentNullException.ThrowIfNull(events);
        _capture = capture;
        _segmenter = segmenter;
        _events = events;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!_capture.Queue.TryRead(out var block))
                {
                    await SuperviseAsync(cancellationToken).ConfigureAwait(false);
                    await Task.Delay(IdlePollInterval, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                _sinceLastBlock.Restart();
                if (!_capture.PttGate || block.Samples.IsEmpty)
                {
                    continue;
                }

                Segment(block);
                ReportDrops();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            _logger?.LogInformation("[AudioPump] 切句循环结束。");
        }
    }

    /// <summary>采集判活与假死重启。只在队列为空时执行，不抢切句。</summary>
    private async Task SuperviseAsync(CancellationToken cancellationToken)
    {
        if (_sinceLastCheck.Elapsed < TimeSpan.FromSeconds(1))
        {
            return;
        }

        _sinceLastCheck.Restart();

        if (!_capture.IsRunning)
        {
            _logger?.LogWarning("[AudioPump] 采集流已停止，尝试重启。");
            await RestartAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // 门控关着时（休眠 / 预热）本来就不该有块，不能当假死处理。
        if (!_capture.PttGate || _sinceLastBlock.Elapsed < StallLimit)
        {
            return;
        }

        _logger?.LogWarning(
            "[AudioPump] 门控已开但 {Seconds:0} 秒没有音频块，判定采集假死，重启采集。",
            _sinceLastBlock.Elapsed.TotalSeconds);
        await RestartAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RestartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_capture.IsRunning)
            {
                await _capture.StopAsync(cancellationToken).ConfigureAwait(false);
            }

            await _capture.StartAsync(cancellationToken).ConfigureAwait(false);
            _logger?.LogInformation("[AudioPump] 采集已重启，IsRunning={IsRunning}。", _capture.IsRunning);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "[AudioPump] 采集重启失败，下个周期再试。");
        }
        finally
        {
            _sinceLastBlock.Restart();
        }
    }

    private void Segment(AudioBlock block)
    {
        try
        {
            var segment = _segmenter.Accept(block.Samples.Span, block.SampleRate);
            if (segment is not null)
            {
                _events.TryPost(new SegmentReadyEvent(segment));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 切句器内部状态可能已不可信，复位后继续下一块；不把异常抛给会话宿主。
            _logger?.LogWarning(ex, "[AudioPump] 切句失败，丢弃该块并复位切句器。");

            try
            {
                _segmenter.Reset();
            }
            catch (Exception resetError)
            {
                _logger?.LogError(resetError, "[AudioPump] 切句器复位失败。");
            }
        }
    }

    private void ReportDrops()
    {
        var dropped = _capture.DroppedCount;
        if (dropped <= _reportedDrops)
        {
            return;
        }

        _reportedDrops = dropped;
        _logger?.LogWarning("[AudioPump] 音频队列溢出，累计丢弃 {Dropped} 块。", dropped);
    }
}
