namespace Netor.Sayinput.Domain.Models;

public enum ClipboardSnapshotKind
{
    Empty,
    RestorableText,
    UnsupportedFormats,
    Unavailable,
}

public sealed record ClipboardSnapshot(
    ClipboardSnapshotKind Kind,
    string? Text,
    string? VersionToken);

public sealed record ClipboardWriteReceipt(
    string OperationId,
    string? VersionToken,
    bool ConditionalRestoreSupported);

public enum ClipboardWriteState
{
    Written,
    Failed,
    Unknown,
}

public sealed record ClipboardWriteResult(
    ClipboardWriteState State,
    ClipboardWriteReceipt? Receipt = null,
    string? Detail = null);

public enum ClipboardRestoreState
{
    Restored,
    SkippedUnsupported,
    SkippedChanged,
    SkippedUnsafe,
    Failed,
}

public sealed record ClipboardRestoreResult(
    ClipboardRestoreState State,
    string? Detail = null);
