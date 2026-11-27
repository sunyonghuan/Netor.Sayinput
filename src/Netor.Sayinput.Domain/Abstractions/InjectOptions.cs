namespace Netor.Sayinput.Domain.Abstractions;

public sealed record InjectOptions(
    bool Paste = true,
    bool RestoreClipboardAfterSuccessfulInjection = true,
    string? TargetWindowTitle = null,
    string? TargetInputName = null);
