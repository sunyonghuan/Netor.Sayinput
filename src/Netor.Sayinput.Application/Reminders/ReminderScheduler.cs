using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Application.Reminders;

/// <summary>
/// 定时检查到点提醒。默认每 60 秒一次，启动后先查一次。
/// 只负责调用检查，不播报，也不进入催办。
/// </summary>
public sealed class ReminderScheduler
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(60);

    private readonly IReminderService _reminders;
    private readonly TimeProvider _time;
    private readonly TimeSpan _interval;

    public ReminderScheduler(IReminderService reminders, TimeProvider? time = null, TimeSpan? interval = null)
    {
        ArgumentNullException.ThrowIfNull(reminders);
        _reminders = reminders;
        _time = time ?? TimeProvider.System;
        _interval = interval is { } value && value > TimeSpan.Zero ? value : DefaultInterval;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _reminders.CheckDueAsync(_time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // 这一轮失败留到下一轮。异常里可能带用户文本，这里不向外写。
            }

            try
            {
                await Task.Delay(_interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }
}
