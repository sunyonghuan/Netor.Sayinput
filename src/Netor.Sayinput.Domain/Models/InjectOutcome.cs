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
}
