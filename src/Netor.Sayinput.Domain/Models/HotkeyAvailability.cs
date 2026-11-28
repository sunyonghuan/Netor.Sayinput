namespace Netor.Sayinput.Domain.Models;

/// <summary>全局热键监听是否可用。权限或桌面协议不够时降级，不崩溃。</summary>
public enum HotkeyAvailability
{
    Unknown = 0,
    Ready = 1,
    PermissionDenied = 2,
    Unsupported = 3,
    Failed = 4,
}
