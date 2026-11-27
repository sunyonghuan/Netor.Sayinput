using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Injection;

public sealed record InjectionExecution(string RequestId, InjectResult Result, IReadOnlyList<string> Warnings);

public sealed class TextInjectionCoordinator
{
    private readonly IClipboardService _clipboard;
    private readonly ITextInjector _injector;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TextInjectionCoordinator(IClipboardService clipboard, ITextInjector injector) { _clipboard = clipboard; _injector = injector; }

    public async Task<InjectionExecution> ExecuteAsync(string text, InjectOptions options, bool allowCopyFallback, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(text);
        var requestId = Guid.NewGuid().ToString("N");
        var warnings = new List<string>();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!options.Paste) return new(requestId, await CopyAsync(text, ct).ConfigureAwait(false), warnings);
            var snapshot = options.RestoreClipboardAfterSuccessfulInjection ? await _clipboard.CaptureAsync(ct).ConfigureAwait(false) : null;
            var prepared = await _clipboard.SetTextAsync(text, ct).ConfigureAwait(false);
            if (prepared.State != ClipboardWriteState.Written || prepared.Receipt is null)
                return new(requestId, InjectResult.NotDispatched(InjectOutcome.ClipboardFailed, prepared.Detail), warnings);
            var injected = await _injector.InjectAsync(text, options, ct).ConfigureAwait(false);
            if (injected.DeliveryState == InjectDeliveryState.Unknown)
            {
                warnings.Add("输入已派发但结果未知，未自动复制、重试、回车或恢复剪贴板。");
                return new(requestId, InjectResult.Unknown(injected.Detail), warnings);
            }
            if (injected.DeliveryState == InjectDeliveryState.NotDispatched && allowCopyFallback)
                return new(requestId, await CopyAsync(text, ct).ConfigureAwait(false), warnings);
            if (!injected.IsSuccess) return new(requestId, injected, warnings);
            if (options.RestoreClipboardAfterSuccessfulInjection && snapshot is not null)
            {
                var restored = await _clipboard.TryRestoreAsync(snapshot, prepared.Receipt, ct).ConfigureAwait(false);
                if (restored.State != ClipboardRestoreState.Restored) warnings.Add($"注入已确认，但原剪贴板未恢复：{restored.Detail ?? restored.State.ToString()}。");
            }
            return new(requestId, injected, warnings);
        }
        finally { _gate.Release(); }
    }

    private async Task<InjectResult> CopyAsync(string text, CancellationToken ct)
    {
        var result = await _clipboard.SetTextAsync(text, ct).ConfigureAwait(false);
        return result.State == ClipboardWriteState.Written ? InjectResult.Copied : InjectResult.NotDispatched(InjectOutcome.ClipboardFailed, result.Detail);
    }
}
