using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 全局热键监听。实现在 Infrastructure，只允许组合根注册。
/// 取消后必须返回，不得在钩子回调里等待本任务。
/// </summary>
public interface IGlobalHotkey
{
    event EventHandler? AvailabilityChanged;

    HotkeyAvailability Availability { get; }

    string? UnavailableReason { get; }

    string StatusText { get; }

    bool CanOpenPermissionSettings { get; }

    void OpenPermissionSettings();

    Task RunAsync(CancellationToken cancellationToken);
}
