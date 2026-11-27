namespace Netor.Sayinput.Domain.Models;

public sealed record InjectResult(
    InjectOutcome Outcome,
    InjectDeliveryState DeliveryState,
    string? Detail = null)
{
    public bool IsSuccess => Outcome == InjectOutcome.Succeeded && DeliveryState == InjectDeliveryState.Confirmed;

    public static InjectResult Success(string? detail = null) =>
        new(InjectOutcome.Succeeded, InjectDeliveryState.Confirmed, detail);

    public static InjectResult NotDispatched(InjectOutcome outcome, string? detail = null) =>
        new(outcome, InjectDeliveryState.NotDispatched, detail);

    public static InjectResult Unknown(string? detail = null) =>
        new(InjectOutcome.DeliveryUnknown, InjectDeliveryState.Unknown, detail);

    public static InjectResult Copied =>
        new(InjectOutcome.CopiedForManualPaste, InjectDeliveryState.NotDispatched);
}