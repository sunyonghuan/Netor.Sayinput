namespace Netor.Sayinput.Domain.Models;

public enum InjectDeliveryState
{
    NotDispatched,
    Confirmed,
    Unknown,
    PasteShortcutDispatched,
}

public enum InjectOutcome
{
    Succeeded,
    CopiedForManualPaste,
    DeliveryUnknown,
    TargetNotFound,
    TargetIsSelf,
    ClipboardFailed,
    SendInputFailed,
    CancelledBeforeDispatch,

    /// <summary>缓冲里没有可发送的文本：是「没东西可发」，不是「找不到窗口」，文案必须分开。</summary>
    NothingToSend,

    /// <summary>
    /// Wayland 门户没有授权远程输入。与 <see cref="SendInputFailed"/> 分开：
    /// 前者是用户在系统弹窗里拒绝或门户缺失（让用户去授权即可），
    /// 后者是已拿到权限但合成按键失败（查焦点、查桌面环境）。两者修法完全不同。
    /// </summary>
    PortalPermissionRequired,
}