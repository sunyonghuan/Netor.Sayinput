using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 从有界队列取块并切句。门控关闭时丢掉块，避免待唤醒音频进入识别。
/// 三条自愈约束（03 §8、§14、FR-AUDIO-09）：
/// 1. 单块切句异常只丢弃该块并复位切句器，泵本身不退出；
/// 2. 采集线程异常退出（设备失效、COM 报错）后由本循环判活并重启；
/// 3. 采集回调长时间不再被调用时，视为设备假死，重启一次。
/// 泵一旦退出就没有音频流入，界面会永久停在「正在说话…」。
/// </summary>
/// <remarks>
/// 判活必须看 <see cref="AudioCapture.CallbackCount"/>（设备回调次数），不能看队列是否为空：
/// 录音时队列被切句循环持续抽干，队列为空是正常状态。早期版本用「队列空满 5 秒」判假死，
/// 结果每次正常说话都可能触发一次多余的重启。
/// </remarks>
public sealed class AudioPump
{
    /// <summary>采集回调这么久没有发生，判定设备假死。按实际块时长（≥ 20 ms）留足余量。</summary>
    private static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromMilliseconds(10);

    private readonly AudioCapture _capture;
    private readonly ISpeechSegmenter _segmenter;
    private readonly IPipelineEventIngress _events;
    private readonly ILogger<AudioPump>? _logger;
    private readonly Stopwatch _sinceLastCallback = Stopwatch.StartNew();
    private readonly Stopwatch _sinceLastCheck = Stopwatch.StartNew();
    private readonly Stopwatch _sinceLastRestart = Stopwatch.StartNew();
    private readonly CaptureBackoff _backoff = new();
    private long _lastCallbackCount;
    private long _reportedDrops;
    private bool _deviceMissingReported;

    /// <summary>设备缺失时上报给界面的提示。只在故障段首次与恢复后各报一次，不刷屏。</summary>
    private static readonly TimeSpan DeviceMissingWarnDuration = TimeSpan.FromSeconds(8);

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
        _lastCallbackCount = capture.CallbackCount;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ObserveCallback();

                if (!_capture.Queue.TryRead(out var block))
                {
                    await SuperviseAsync(cancellationToken).ConfigureAwait(false);
                    await Task.Delay(IdlePollInterval, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                MarkCaptureHealthy();

                // 门控关着（休眠 / 预热）时队列里可能还有唤醒期残留块，直接丢掉。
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

    /// <summary>
    /// 以采集回调为心跳更新「设备是否还在出声」。回调计数只在 <see cref="AudioCapture.Accept"/> 里递增，
    /// 被门控丢弃的块也计数，所以不用担心休眠态把正常设备判成假死。
    /// </summary>
    private void ObserveCallback()
    {
        var count = _capture.CallbackCount;
        if (count == Interlocked.Read(ref _lastCallbackCount))
        {
            return;
        }

        Interlocked.Exchange(ref _lastCallbackCount, count);
        _sinceLastCallback.Restart();
        MarkCaptureHealthy();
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
            // 设备被拔掉时每秒重试一次毫无意义，只会把同一行错误刷满日志。
            // 按退避递增，插回后最多 30 秒内一定会重试到（FR-AUDIO-09）。
            if (!_backoff.IsReady(_sinceLastRestart.Elapsed))
            {
                return;
            }

            _logger?.LogWarning(
                "[AudioPump] 采集流已停止，第 {Failures} 次尝试重启（间隔 {Delay:0} 秒）。",
                _backoff.Failures + 1,
                _backoff.Delay.TotalSeconds);
            await RestartAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // 门控关着时（休眠 / 预热）本来就不该有回调，不能当假死处理。
        if (!_capture.PttGate || _sinceLastCallback.Elapsed < StallLimit)
        {
            return;
        }

        _logger?.LogWarning(
            "[AudioPump] 门控已开但采集回调 {Seconds:0} 秒没有触发，判定设备假死，重启采集。",
            _sinceLastCallback.Elapsed.TotalSeconds);
        await RestartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>收到音频块或回调心跳：采集恢复正常，退避归零，并允许下次设备丢失重新播报。</summary>
    private void MarkCaptureHealthy()
    {
        if (_backoff.Failures > 0)
        {
            _logger?.LogInformation("[AudioPump] 采集已恢复，此前连续失败 {Failures} 次。", _backoff.Failures);
        }

        _backoff.RecordSuccess();
        _deviceMissingReported = false;
    }

    private async Task RestartAsync(CancellationToken cancellationToken)
    {
        _sinceLastRestart.Restart();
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
            // 输入设备缺失是用户侧可修复的问题，不能只当一条堆栈错误刷日志；
            // 但也不能每次都刷：同一次「设备不在」只在首次与恢复后各提示一次。
            if (ex is AudioDeviceUnavailableException)
            {
                _backoff.RecordFailure();
                if (!_deviceMissingReported)
                {
                    _deviceMissingReported = true;
                    _logger?.LogWarning(ex, "[AudioPump] 没有可用的录音设备，暂停重试直到设备恢复。");
                    // 只写日志的话用户看到的是卡在「正在说话…」而不知道原因（FR-AUDIO-09）。
                    // 同一故障段只报一次，恢复后 _deviceMissingReported 会被复位。
                    _events.TryPost(new WarningRaisedEvent(
                        AudioWarnings.DeviceMissing,
                        DeviceMissingWarnDuration));
                }

                return;
            }

            _backoff.RecordFailure();
            _logger?.LogError(
                ex,
                "[AudioPump] 采集重启失败，{Delay:0} 秒后再试。",
                _backoff.Delay.TotalSeconds);
            if (!_deviceMissingReported)
            {
                // 设备还在但打不开（被独占、权限、驱动异常）：和「设备不在」是不同的原因，
                // 用户要能做的是去关其它占用程序，不是找麦克风。
                _deviceMissingReported = true;
                _events.TryPost(new WarningRaisedEvent(
                    AudioWarnings.DeviceOpenFailed,
                    DeviceMissingWarnDuration));
            }
        }
        finally
        {
            // 重启后重新计时，避免紧接着又判一次假死。
            _sinceLastCallback.Restart();
            Interlocked.Exchange(ref _lastCallbackCount, _capture.CallbackCount);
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
