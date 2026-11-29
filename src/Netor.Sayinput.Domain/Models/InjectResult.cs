namespace Netor.Sayinput.Domain.Models;

public sealed record InjectResult(
    InjectOutcome Outcome,
    InjectDeliveryState Delivery,
    string? Detail = null)
{
    /// <summary>按平台约定完成发送。只有 Confirmed 表示目标文本已经确认。</summary>
    public bool IsSuccess => Outcome == InjectOutcome.Succeeded
                           && Delivery is InjectDeliveryState.Confirmed or InjectDeliveryState.PasteShortcutDispatched;

    public static readonly InjectResult PasteDispatched =
        new(InjectOutcome.Succeeded, InjectDeliveryState.PasteShortcutDispatched);

    public static readonly InjectResult Success =
        new(InjectOutcome.Succeeded, InjectDeliveryState.Confirmed);

    public static InjectResult NotDispatched(InjectOutcome outcome, string? detail = null) =>
        new(outcome, InjectDeliveryState.NotDispatched, detail);

    public static InjectResult Unknown(string? detail = null) =>
        new(InjectOutcome.DeliveryUnknown, InjectDeliveryState.Unknown, detail);

    public static readonly InjectResult Copied =
        new(InjectOutcome.CopiedForManualPaste, InjectDeliveryState.NotDispatched);
}
