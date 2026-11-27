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
    TargetNotFound,
    TargetIsSelf,
    ClipboardFailed,
    SendInputFailed,
    DeliveryUnknown,
}