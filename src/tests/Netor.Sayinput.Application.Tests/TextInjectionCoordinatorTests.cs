using Netor.Sayinput.Application.Injection;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class TextInjectionCoordinatorTests
{
    [TestMethod]
    public async Task ConfirmedInjection_RestoresClipboard()
    {
        var clipboard = new FakeClipboard { Snapshot = new(ClipboardSnapshotKind.RestorableText, "old", "1") };
        clipboard.WriteResult = new(ClipboardWriteState.Written, new("op", "2", true));
        var injector = new FakeInjector { Result = InjectResult.Success() };
        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("new", new(), true, CancellationToken.None);

        Assert.IsTrue(result.Result.IsSuccess);
        Assert.AreEqual(1, clipboard.RestoreCalls);
        Assert.AreEqual(0, clipboard.WriteCalls - 1);
    }

    [TestMethod]
    public async Task NotDispatched_UsesCopyFallback()
    {
        var clipboard = new FakeClipboard { WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)) };
        var injector = new FakeInjector { Result = InjectResult.NotDispatched(InjectOutcome.TargetNotFound) };
        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("text", new(), true, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.CopiedForManualPaste, result.Result.Outcome);
        Assert.AreEqual(2, clipboard.WriteCalls);
        Assert.AreEqual(0, clipboard.RestoreCalls);
    }

    [TestMethod]
    public async Task Unknown_DoesNotCopyOrRestore()
    {
        var clipboard = new FakeClipboard { Snapshot = new(ClipboardSnapshotKind.RestorableText, "old", "1"), WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)) };
        var injector = new FakeInjector { Result = InjectResult.Unknown() };
        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("text", new(), true, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.DeliveryUnknown, result.Result.Outcome);
        Assert.AreEqual(1, clipboard.WriteCalls);
        Assert.AreEqual(0, clipboard.RestoreCalls);
        Assert.HasCount(1, result.Warnings);
    }

    [TestMethod]
    public async Task CopyOnly_DoesNotInvokeInjector()
    {
        var clipboard = new FakeClipboard { WriteResult = new(ClipboardWriteState.Written, new("op", "2", true)) };
        var injector = new FakeInjector();
        var result = await new TextInjectionCoordinator(clipboard, injector).ExecuteAsync("text", new(Paste: false), true, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.CopiedForManualPaste, result.Result.Outcome);
        Assert.AreEqual(0, injector.Calls);
    }

    private sealed class FakeClipboard : IClipboardService
    {
        public ClipboardSnapshot Snapshot { get; set; } = new(ClipboardSnapshotKind.Empty, null, "0");
        public ClipboardWriteResult WriteResult { get; set; } = new(ClipboardWriteState.Failed, Detail: "not configured");
        public int WriteCalls { get; private set; }
        public int RestoreCalls { get; private set; }
        public Task<ClipboardSnapshot> CaptureAsync(CancellationToken ct) => Task.FromResult(Snapshot);
        public Task<ClipboardWriteResult> SetTextAsync(string text, CancellationToken ct) { WriteCalls++; return Task.FromResult(WriteResult); }
        public Task<ClipboardRestoreResult> TryRestoreAsync(ClipboardSnapshot snapshot, ClipboardWriteReceipt receipt, CancellationToken ct) { RestoreCalls++; return Task.FromResult(new ClipboardRestoreResult(ClipboardRestoreState.Restored)); }
    }

    private sealed class FakeInjector : ITextInjector
    {
        public InjectResult Result { get; init; } = InjectResult.NotDispatched(InjectOutcome.TargetNotFound);
        public int Calls { get; private set; }
        public Task<InjectResult> InjectAsync(string text, InjectOptions options, CancellationToken ct) { Calls++; return Task.FromResult(Result); }
        public Task<bool> SendEnterAsync(CancellationToken ct) => Task.FromResult(true);
        public Task SendBackspaceAsync(int count, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> ClickPermissionButtonAsync(string? windowTitle, CancellationToken ct) => Task.FromResult(false);
    }
}
