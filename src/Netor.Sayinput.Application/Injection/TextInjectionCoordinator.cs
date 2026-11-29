using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Injection;

public sealed record InjectionExecution(string RequestId, InjectResult Result, IReadOnlyList<string> Warnings, bool CopyOnly = false, InjectOutcome? FailureCause = null);

/// <summary>
/// 串行编排注入、复制降级与剪贴板恢复。注入器只负责定位与输入，
/// 剪贴板快照/写入/恢复由本类调用 <see cref="IClipboardService"/> 完成。
/// </summary>
public sealed class TextInjectionCoordinator
{
    private readonly IClipboardService _clipboard;
    private readonly ITextInjector _injector;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TextInjectionCoordinator(IClipboardService clipboard, ITextInjector injector)
    {
        _clipboard = clipboard;
        _injector = injector;
    }

    public async Task<InjectionExecution> ExecuteAsync(
        string text,
        InjectOptions options,
        bool allowCopyFallback,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(text);
        var requestId = Guid.NewGuid().ToString("N");
        var warnings = new List<string>();
        var gateAcquired = false;
        var dispatched = false;
        var confirmed = false;

        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            gateAcquired = true;
            // 显式仅复制：不定位、不派发、不回车、不恢复。
            if (!options.Paste)
                return new(requestId, await CopyAsync(text, ct).ConfigureAwait(false), warnings, CopyOnly: true);

            // 自动粘贴前由 Application 捕获可恢复快照并写入目标文本，取得本次 receipt。
            var snapshot = options.RestoreClipboardAfterSuccessfulInjection && !_injector.RequiresClipboardForDeferredPaste
                ? await _clipboard.CaptureAsync(ct).ConfigureAwait(false)
                : null;

            var prepared = await _clipboard.SetTextAsync(text, ct).ConfigureAwait(false);
            if (prepared.State != ClipboardWriteState.Written || prepared.Receipt is null)
                return new(requestId, InjectResult.NotDispatched(InjectOutcome.ClipboardFailed, prepared.Detail), warnings);

            // 派发前取消：不调用注入器，缓冲由调用方保留。
            if (ct.IsCancellationRequested)
                return new(requestId, InjectResult.NotDispatched(InjectOutcome.CancelledBeforeDispatch, "派发前已取消。"), warnings);

            dispatched = true;
            var injected = await _injector.InjectAsync(text, prepared.Receipt, options, ct).ConfigureAwait(false);

            if (injected.Delivery == InjectDeliveryState.Unknown)
            {
                warnings.Add("输入已派发但结果未知，未自动复制、重试、回车或恢复剪贴板。");
                return new(requestId, injected, warnings);
            }

            dispatched = injected.Delivery != InjectDeliveryState.NotDispatched;
            if (injected.Delivery == InjectDeliveryState.NotDispatched && allowCopyFallback)
                return new(requestId, await CopyAsync(text, ct).ConfigureAwait(false), warnings, FailureCause: injected.Outcome);

            if (!injected.IsSuccess)
                return new(requestId, injected, warnings);
            if (injected.Delivery == InjectDeliveryState.PasteShortcutDispatched)
                return new(requestId, injected, warnings);

            confirmed = true;

            if (options.RestoreClipboardAfterSuccessfulInjection && snapshot is not null)
            {
                var restored = await _clipboard.TryRestoreAsync(snapshot, prepared.Receipt, ct).ConfigureAwait(false);
                if (restored.State != ClipboardRestoreState.Restored)
                    warnings.Add($"注入已确认，但原剪贴板未恢复：{restored.Detail ?? restored.State.ToString()}。");
            }

            return new(requestId, injected, warnings);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return confirmed
                ? new(requestId, InjectResult.Success, ["注入已确认，但后续剪贴板操作被取消。"])
                : dispatched
                    ? new(requestId, InjectResult.Unknown("输入派发后取消，结果未知。"), ["输入已派发但结果未知，未自动复制、重试、回车或恢复剪贴板。"])
                    : new(requestId, InjectResult.NotDispatched(InjectOutcome.CancelledBeforeDispatch, "派发前已取消。"), warnings);
        }
        catch (Exception ex) when (confirmed && ex is not OutOfMemoryException)
        {
            return new(requestId, InjectResult.Success, [$"注入已确认，但恢复剪贴板失败：{ex.GetType().Name}。"]);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            var failure = dispatched ? InjectResult.Unknown(ex.GetType().Name)
                : InjectResult.NotDispatched(InjectOutcome.ClipboardFailed, ex.GetType().Name);
            return new(requestId, failure, warnings);
        }
        finally
        {
            if (gateAcquired)
            {
                _gate.Release();
            }
        }
    }

    private async Task<InjectResult> CopyAsync(string text, CancellationToken ct)
    {
        var result = await _clipboard.SetTextAsync(text, ct).ConfigureAwait(false);
        return result.State == ClipboardWriteState.Written
            ? InjectResult.Copied
            : InjectResult.NotDispatched(InjectOutcome.ClipboardFailed, result.Detail);
    }
}
