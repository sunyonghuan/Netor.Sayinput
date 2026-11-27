using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

public interface ITextInjector
{
    Task<InjectResult> InjectAsync(string text, InjectOptions options, CancellationToken ct);

    Task<bool> SendEnterAsync(CancellationToken ct);

    Task SendBackspaceAsync(int count, CancellationToken ct);

    Task<bool> ClickPermissionButtonAsync(string? windowTitle, CancellationToken ct);
}