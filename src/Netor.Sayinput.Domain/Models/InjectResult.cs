namespace Netor.Sayinput.Domain.Models;

public sealed record InjectResult(
    InjectOutcome Outcome,
    InjectDeliveryState Delivery,
    string? Detail = null)
{
    /// <summary>只有 Delivery=Confirmed 且 Outcome=Succeeded 才算目标已写入。</summary>
    public bool IsSuccess => Outcome == InjectOutcome.Succeeded
                           && Delivery == InjectDeliveryState.Confirmed;

    public static readonly InjectResult Success =
        new(InjectOutcome.Succeeded, InjectDeliveryState.Confirmed);

    public static InjectResult NotDispatched(InjectOutcome outcome, string? detail = null) =>
        new(outcome, InjectDeliveryState.NotDispatched, detail);

    public static InjectResult Unknown(string? detail = null) =>
        new(InjectOutcome.DeliveryUnknown, InjectDeliveryState.Unknown, detail);

    public static readonly InjectResult Copied =
        new(InjectOutcome.CopiedForManualPaste, InjectDeliveryState.NotDispatched);
}
