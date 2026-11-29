using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;


namespace Netor.Sayinput.Infrastructure.Platform.Input;

public sealed partial class GlobalHotkeyPump
{
    private void PublishAvailability()
    {
        var availability = _source.Availability;
        if (availability == _reported)
        {
            return;
        }

        _reported = availability;
        AvailabilityChanged?.Invoke(this, EventArgs.Empty);
        if (availability == HotkeyAvailability.Unknown)
        {
            return;
        }

        if (availability == HotkeyAvailability.Ready)
        {
            _logger.LogInformation("全局热键已安装");
            if (_tracker.Count == 0)
            {
                PostOnce("未配置按住说话快捷键");
            }

            return;
        }

        var reason = _source.UnavailableReason ?? "全局热键不可用";
        _logger.LogWarning("全局热键不可用：{Reason}", reason);
        PostOnce(reason);
    }

    private void WatchChord()
    {
        var now = DateTimeOffset.UtcNow;
        if (now < _nextWatch)
        {
            return;
        }

        _nextWatch = now.AddMilliseconds(500);
        if (!_tracker.IsActive)
        {
            return;
        }

        var limit = TimeSpan.FromSeconds(_settings.Current.Ptt.MaxTalkSeconds);
        if (!HotkeyWatch.ShouldForceEnd(_tracker.IsActive, _tracker.PressedAt, now, limit))
        {
            return;
        }

        _ = _tracker.CancelHold(now);
    }

    private void PostOnce(string text)
    {
        if (Interlocked.Exchange(ref _availabilityPosted, 1) == 0)
        {
            _ingress.TryPost(new WarningRaisedEvent(text, TimeSpan.FromSeconds(8)));
        }
    }

    private void ApplySwallow(AppOptions options) =>
        _source.SetWindowsSwallow(
            options.Ptt.SuppressWindowsKey && _tracker.ContainsLeftWindows,
            options.Ptt.SuppressWindowsKey && _tracker.ContainsRightWindows);

}
