using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

public interface IClipboardService
{
    Task<ClipboardSnapshot> CaptureAsync(CancellationToken ct);

    Task<ClipboardWriteResult> SetTextAsync(string text, CancellationToken ct);

    Task<ClipboardRestoreResult> TryRestoreAsync(
        ClipboardSnapshot snapshot,
        ClipboardWriteReceipt receipt,
        CancellationToken ct);
}
