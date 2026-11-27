using System.Runtime.InteropServices;
using System.Text;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Clipboard;

public sealed class WindowsClipboardService : IClipboardService
{
    public Task<ClipboardSnapshot> CaptureAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Task.FromResult(new ClipboardSnapshot(ClipboardSnapshotKind.Unavailable, null, null));
        return Task.FromResult(NativeClipboard.TryRead(out var text, out var seq) ? new ClipboardSnapshot(text is null ? ClipboardSnapshotKind.Empty : ClipboardSnapshotKind.RestorableText, text, seq.ToString()) : new ClipboardSnapshot(ClipboardSnapshotKind.Unavailable, null, null));
    }
    public Task<ClipboardWriteResult> SetTextAsync(string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Task.FromResult(new ClipboardWriteResult(ClipboardWriteState.Failed, Detail: "Windows clipboard is unavailable."));
        return Task.FromResult(NativeClipboard.TryWrite(text, out var seq) ? new ClipboardWriteResult(ClipboardWriteState.Written, new ClipboardWriteReceipt(Guid.NewGuid().ToString("N"), seq.ToString(), true)) : new ClipboardWriteResult(ClipboardWriteState.Failed, Detail: "SetClipboardData failed."));
    }
    public Task<ClipboardRestoreResult> TryRestoreAsync(ClipboardSnapshot snapshot, ClipboardWriteReceipt receipt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (snapshot.Kind is ClipboardSnapshotKind.UnsupportedFormats or ClipboardSnapshotKind.Unavailable) return Task.FromResult(new ClipboardRestoreResult(ClipboardRestoreState.SkippedUnsupported, "原剪贴板不可保真恢复。"));
        if (!receipt.ConditionalRestoreSupported || snapshot.VersionToken is null || receipt.VersionToken is null) return Task.FromResult(new ClipboardRestoreResult(ClipboardRestoreState.SkippedUnsafe, "平台不支持条件恢复。"));
        if (!uint.TryParse(receipt.VersionToken, out var expected) || NativeClipboard.GetSequence() != expected) return Task.FromResult(new ClipboardRestoreResult(ClipboardRestoreState.SkippedChanged, "剪贴板已被外部修改。"));
        return Task.FromResult(NativeClipboard.TryWrite(snapshot.Text ?? string.Empty, out _) ? new ClipboardRestoreResult(ClipboardRestoreState.Restored) : new ClipboardRestoreResult(ClipboardRestoreState.Failed, "恢复剪贴板失败。"));
    }
    private static class NativeClipboard
    {
        private const uint UnicodeText = 13, GlobalMoveableZeroInit = 0x42;
        [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(nint owner);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern bool EmptyClipboard();
        [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
        [DllImport("user32.dll")] static extern nint SetClipboardData(uint format, nint data);
        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
        [DllImport("kernel32.dll")] static extern nint GlobalAlloc(uint flags, nuint bytes);
        [DllImport("kernel32.dll")] static extern nint GlobalLock(nint memory);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint memory);
        [DllImport("kernel32.dll")] static extern nint GlobalFree(nint memory);
        public static uint GetSequence() => GetClipboardSequenceNumber();
        public static bool TryRead(out string? text, out uint sequence)
        {
            text = null; sequence = GetSequence(); if (!OpenClipboard(0)) return false;
            try { var handle = GetClipboardData(UnicodeText); if (handle == 0) return true; var ptr = GlobalLock(handle); if (ptr == 0) return false; try { text = Marshal.PtrToStringUni(ptr); return true; } finally { GlobalUnlock(handle); } } finally { CloseClipboard(); }
        }
        public static bool TryWrite(string text, out uint sequence)
        {
            sequence = 0;
            var bytes = Encoding.Unicode.GetBytes(text + "\\0");
            var memory = GlobalAlloc(GlobalMoveableZeroInit, (nuint)bytes.Length);
            if (memory == 0) return false;
            var ptr = GlobalLock(memory);
            if (ptr == 0) { GlobalFree(memory); return false; }
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            GlobalUnlock(memory);
            if (!OpenClipboard(0)) { GlobalFree(memory); return false; }
            try
            {
                if (!EmptyClipboard() || SetClipboardData(UnicodeText, memory) == 0) { GlobalFree(memory); return false; }
            }
            finally { CloseClipboard(); }
            sequence = GetSequence();
            return sequence != 0;
        }
    }
}
