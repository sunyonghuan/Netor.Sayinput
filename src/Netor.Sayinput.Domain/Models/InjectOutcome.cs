namespace Netor.Sayinput.Domain.Models;

public enum InjectDeliveryState
{
    NotDispatched,
    Confirmed,
    Unknown,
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
