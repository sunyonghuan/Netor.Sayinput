using Netor.Sayinput.Application.Injection;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class TextInjectionCoordinatorTests
{
    [TestMethod]
    public async Task ConfirmedInjection_RestoreOff_DoesNotCaptureOrRestore()
    {
        var clipboard = new FakeClipboard
        {
            Snapshot = new(ClipboardSnapshotKind.RestorableText, "old", "1"),
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)),
        };
        var injector = new FakeInjector { Result = InjectResult.Success };
        var options = new InjectOptions(RestoreClipboardAfterSuccessfulInjection: false);

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("new", options, true, CancellationToken.None);

        Assert.IsTrue(result.Result.IsSuccess);
        Assert.AreEqual(0, clipboard.CaptureCalls);
        Assert.AreEqual(1, clipboard.WriteCalls);
        Assert.AreEqual(0, clipboard.RestoreCalls);
        Assert.AreEqual(0, result.Warnings.Count);
    }

    [TestMethod]
    public async Task ConfirmedInjection_RestoreOn_TriesConditionalRestoreOnce()
    {
        var clipboard = new FakeClipboard
        {
            Snapshot = new(ClipboardSnapshotKind.RestorableText, "old", "1"),
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)),
        };
        var injector = new FakeInjector { Result = InjectResult.Success };

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("new", new(), true, CancellationToken.None);

        Assert.IsTrue(result.Result.IsSuccess);
        Assert.AreEqual(1, clipboard.CaptureCalls);
        Assert.AreEqual(1, clipboard.WriteCalls);
        Assert.AreEqual(1, clipboard.RestoreCalls);
        Assert.AreEqual(0, result.Warnings.Count);
    }

    [TestMethod]
    public async Task PasteShortcutDispatched_CompletesWithoutRestoringClipboard()
    {
        var clipboard = new FakeClipboard
        {
            Snapshot = new(ClipboardSnapshotKind.RestorableText, "old", "1"),
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", false)),
        };
        var injector = new FakeInjector { RequiresClipboardForDeferredPaste = true, Result = InjectResult.PasteDispatched };
        var execution = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("new", new(), true, CancellationToken.None);

        Assert.IsTrue(execution.Result.IsSuccess);
        Assert.AreEqual(0, clipboard.CaptureCalls);
        Assert.AreEqual(1, clipboard.WriteCalls);
        Assert.AreEqual(0, clipboard.RestoreCalls);
    }

    [TestMethod]
    public async Task UnsupportedSnapshot_SkipsRestoreWithWarning()
    {
        var clipboard = new FakeClipboard
        {
            Snapshot = new(ClipboardSnapshotKind.UnsupportedFormats, null, null),
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)),
            RestoreResult = new(ClipboardRestoreState.SkippedUnsupported, "原剪贴板不可保真恢复。"),
        };
        var injector = new FakeInjector { Result = InjectResult.Success };

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("new", new(), true, CancellationToken.None);

        Assert.IsTrue(result.Result.IsSuccess);
        Assert.AreEqual(1, clipboard.RestoreCalls);
        Assert.HasCount(1, result.Warnings);
    }

    [TestMethod]
    public async Task RestoreNotSupported_SkipsRestoreWithWarning()
    {
        var clipboard = new FakeClipboard
        {
            Snapshot = new(ClipboardSnapshotKind.RestorableText, "old", "1"),
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", false)),
            RestoreResult = new(ClipboardRestoreState.SkippedUnsafe, "平台不支持条件恢复。"),
        };
        var injector = new FakeInjector { Result = InjectResult.Success };

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("new", new(), true, CancellationToken.None);

        Assert.IsTrue(result.Result.IsSuccess);
        Assert.AreEqual(1, clipboard.RestoreCalls);
        Assert.HasCount(1, result.Warnings);
    }

    [TestMethod]
    public async Task NotDispatched_UsesCopyFallback_KeepsClipboard()
    {
        var clipboard = new FakeClipboard
        {
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)),
        };
        var injector = new FakeInjector { Result = InjectResult.NotDispatched(InjectOutcome.TargetNotFound) };

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("text", new(), true, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.CopiedForManualPaste, result.Result.Outcome);
        Assert.AreEqual(2, clipboard.WriteCalls);
        Assert.AreEqual(0, clipboard.RestoreCalls);
    }

    [TestMethod]
    public async Task NotDispatched_CopyFails_ReturnsFailure()
    {
        var clipboard = new FakeClipboard
        {
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)),
            FallbackWriteResult = new(ClipboardWriteState.Failed, Detail: "SetClipboardData failed."),
        };
        var injector = new FakeInjector { Result = InjectResult.NotDispatched(InjectOutcome.TargetNotFound) };

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("text", new(), true, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.ClipboardFailed, result.Result.Outcome);
        Assert.AreEqual(2, clipboard.WriteCalls);
        Assert.AreEqual(0, clipboard.RestoreCalls);
    }

    [TestMethod]
    public async Task Unknown_DoesNotCopyOrRestore()
    {
        var clipboard = new FakeClipboard
        {
            Snapshot = new(ClipboardSnapshotKind.RestorableText, "old", "1"),
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)),
        };
        var injector = new FakeInjector { Result = InjectResult.Unknown() };

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("text", new(), true, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.DeliveryUnknown, result.Result.Outcome);
        Assert.AreEqual(1, clipboard.WriteCalls);
        Assert.AreEqual(0, clipboard.RestoreCalls);
        Assert.HasCount(1, result.Warnings);
    }

    [TestMethod]
    public async Task CopyOnly_Written_DoesNotInvokeInjector()
    {
        var clipboard = new FakeClipboard { WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)) };
        var injector = new FakeInjector();

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("text", new(Paste: false), true, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.CopiedForManualPaste, result.Result.Outcome);
        Assert.AreEqual(0, injector.Calls);
        Assert.AreEqual(0, clipboard.CaptureCalls);
        Assert.AreEqual(0, clipboard.RestoreCalls);
    }

    [TestMethod]
    public async Task CopyOnly_Failed_ReturnsFailure()
    {
        var clipboard = new FakeClipboard { WriteResult = new(ClipboardWriteState.Failed, Detail: "SetClipboardData failed.") };
        var injector = new FakeInjector();

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("text", new(Paste: false), true, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.ClipboardFailed, result.Result.Outcome);
        Assert.AreEqual(0, injector.Calls);
    }

    [TestMethod]
    public async Task CopyOnly_Unknown_ReturnsFailure()
    {
        var clipboard = new FakeClipboard { WriteResult = new(ClipboardWriteState.Unknown, Detail: "不可确认。") };
        var injector = new FakeInjector();

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("text", new(Paste: false), true, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.ClipboardFailed, result.Result.Outcome);
        Assert.AreEqual(0, injector.Calls);
    }

    [TestMethod]
    public async Task CancelledBeforeDispatch_DoesNotInvokeInjector()
    {
        var clipboard = new FakeClipboard
        {
            Snapshot = new(ClipboardSnapshotKind.RestorableText, "old", "1"),
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)),
        };
        var injector = new FakeInjector { Result = InjectResult.Success };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("text", new(), true, cts.Token);

        Assert.AreEqual(InjectOutcome.CancelledBeforeDispatch, result.Result.Outcome);
        Assert.AreEqual(0, injector.Calls);
        Assert.AreEqual(0, clipboard.RestoreCalls);
    }

    [TestMethod]
    public async Task ConcurrentRequests_AreSerialized()
    {
        var clipboard = new FakeClipboard
        {
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)),
        };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        clipboard.BeforeSetText = async () =>
        {
            firstEntered.TrySetResult();
            await gate.Task.WaitAsync(TimeSpan.FromSeconds(5));
        };
        var injector = new FakeInjector { Result = InjectResult.Success };

        var coordinator = new TextInjectionCoordinator(clipboard, injector);
        var first = coordinator.ExecuteAsync("one", new(), true, CancellationToken.None);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = coordinator.ExecuteAsync("two", new(), true, CancellationToken.None);
        Assert.IsFalse(second.IsCompleted);
        Assert.AreEqual(1, clipboard.WriteCalls);

        gate.TrySetResult();
        await Task.WhenAll(first, second);
        Assert.AreEqual(2, clipboard.WriteCalls);
    }

    [TestMethod]
    public async Task RestoreThrows_KeepsConfirmedResultAndWarning()
    {
        var clipboard = new FakeClipboard
        {
            WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)),
            RestoreException = new InvalidOperationException("restore failed"),
        };
        var injector = new FakeInjector { Result = InjectResult.Success };
        var execution = await new TextInjectionCoordinator(clipboard, injector)
            .ExecuteAsync("text", new(), true, CancellationToken.None);
        Assert.IsTrue(execution.Result.IsSuccess);
        Assert.HasCount(1, execution.Warnings);
        Assert.AreEqual(1, clipboard.WriteCalls);
        Assert.AreEqual(1, injector.Calls);
    }
    private sealed class FakeClipboard : IClipboardService
    {
        public ClipboardSnapshot Snapshot { get; set; } = new(ClipboardSnapshotKind.Empty, null, "0");
        public ClipboardWriteResult WriteResult { get; set; } = new(ClipboardWriteState.Failed, Detail: "not configured");
        public ClipboardWriteResult? FallbackWriteResult { get; set; }
        public ClipboardRestoreResult RestoreResult { get; set; } = new(ClipboardRestoreState.Restored);
        public Exception? RestoreException { get; set; }
        public Func<Task>? BeforeSetText { get; set; }
        public int WriteCalls { get; private set; }
        public int RestoreCalls { get; private set; }
        public int CaptureCalls { get; private set; }

        public Task<ClipboardSnapshot> CaptureAsync(CancellationToken ct)
        {
            CaptureCalls++;
            return Task.FromResult(Snapshot);
        }

        public async Task<ClipboardWriteResult> SetTextAsync(string text, CancellationToken ct)
        {
            WriteCalls++;
            if (BeforeSetText is not null) await BeforeSetText();
            return FallbackWriteResult is not null && WriteCalls > 1 ? FallbackWriteResult : WriteResult;
        }

        public Task<ClipboardRestoreResult> TryRestoreAsync(ClipboardSnapshot snapshot, ClipboardWriteReceipt receipt, CancellationToken ct)
        {
            RestoreCalls++;
            if (RestoreException is not null) throw RestoreException;
            return Task.FromResult(RestoreResult);
        }
    }

    private sealed class FakeInjector : ITextInjector
    {
        public bool RequiresClipboardForDeferredPaste { get; init; }
        public InjectResult Result { get; init; } = InjectResult.NotDispatched(InjectOutcome.TargetNotFound);
        public int Calls { get; private set; }

        public Task<InjectResult> InjectAsync(string text, ClipboardWriteReceipt? clipboardReceipt, InjectOptions options, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Result);
        }

        public Task<bool> SendEnterAsync(CancellationToken ct) => Task.FromResult(true);
        public Task SendBackspaceAsync(int count, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> ClickPermissionButtonAsync(string? windowTitle, CancellationToken ct) => Task.FromResult(false);
    }
}
