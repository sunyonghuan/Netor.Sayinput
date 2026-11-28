using System.Diagnostics;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Clipboard;

/// <summary>
/// macOS 使用 pbcopy/pbpaste，Linux 依次尝试 wl-copy 与 xclip。
/// 找不到工具时写入失败，让上层保留缓冲。
/// </summary>
public sealed class UnixClipboardService : IClipboardService
{
    public Task<ClipboardSnapshot> CaptureAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var text = TryRead();
        var kind = text is null ? ClipboardSnapshotKind.Unavailable : ClipboardSnapshotKind.RestorableText;
        return Task.FromResult(new ClipboardSnapshot(kind, text, Guid.NewGuid().ToString("N")));
    }

    public Task<ClipboardWriteResult> SetTextAsync(string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ok = TryWrite(text);
        if (!ok)
        {
            return Task.FromResult(new ClipboardWriteResult(ClipboardWriteState.Failed, null, "系统剪贴板工具不可用。"));
        }

        var receipt = new ClipboardWriteReceipt(Guid.NewGuid().ToString("N"), null, false);
        return Task.FromResult(new ClipboardWriteResult(ClipboardWriteState.Written, receipt));
    }

    public Task<ClipboardRestoreResult> TryRestoreAsync(
        ClipboardSnapshot snapshot,
        ClipboardWriteReceipt receipt,
        CancellationToken ct)
    {
        _ = receipt;
        ct.ThrowIfCancellationRequested();
        if (snapshot.Kind != ClipboardSnapshotKind.RestorableText || snapshot.Text is null)
        {
            return Task.FromResult(new ClipboardRestoreResult(ClipboardRestoreState.SkippedUnsupported, snapshot.Kind.ToString()));
        }

        return Task.FromResult(TryWrite(snapshot.Text)
            ? new ClipboardRestoreResult(ClipboardRestoreState.Restored)
            : new ClipboardRestoreResult(ClipboardRestoreState.Failed, "恢复剪贴板失败。"));
    }

    private static string? TryRead()
    {
        if (OperatingSystem.IsMacOS())
        {
            return Run("pbpaste", "", true);
        }

        return Run("wl-paste", "--no-newline", true) ?? Run("xclip", "-selection clipboard -o", true);
    }

    private static bool TryWrite(string text)
    {
        if (OperatingSystem.IsMacOS())
        {
            return Run("pbcopy", "", false, text) is not null;
        }

        return Run("wl-copy", "", false, text) is not null
            || Run("xclip", "-selection clipboard", false, text) is not null;
    }

    private static string? Run(string file, string arguments, bool read, string? stdin = null)
    {
        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = file,
                Arguments = arguments,
                RedirectStandardInput = stdin is not null,
                RedirectStandardOutput = read,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (!process.Start())
            {
                return null;
            }

            if (stdin is not null)
            {
                process.StandardInput.Write(stdin);
                process.StandardInput.Close();
            }

            var output = read ? process.StandardOutput.ReadToEnd() : string.Empty;
            process.WaitForExit(2000);
            return process.ExitCode == 0 ? output : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
