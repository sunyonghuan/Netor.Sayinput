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
}
