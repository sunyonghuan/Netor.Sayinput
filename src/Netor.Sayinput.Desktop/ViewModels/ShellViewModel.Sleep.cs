using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Realtime;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 托盘 / 胶囊菜单「立即休眠」：听写态投递空闲事件，助理通话态直接结束实时会话。
/// </summary>
public sealed partial class ShellViewModel
{
    private void RequestSleep()
    {
        if (_assistant is { IsActive: true })
        {
            // 助理通话中：主状态机是 Sleeping，IdleTimeoutEvent 会被忽略；
            // 改为直接结束实时会话。
            _ = HangUpAssistantAsync();
            return;
        }

        if (_machine.Current.Status == AppState.Listening)
        {
            _ingress.TryPost(new IdleTimeoutEvent("tray"));
        }
    }

    /// <summary>
    /// 等待助理会话收尾；界面命令即发即忘，这里只负责不让异常冒到 UI 线程。
    /// </summary>
    private async Task HangUpAssistantAsync()
    {
        try
        {
            await _assistant!.HangUpAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Shell] 立即休眠结束时助理会话异常。");
        }

        OnPropertyChanged(nameof(StatusTip));
        OnPropertyChanged(nameof(PanelStatus));
    }
}
