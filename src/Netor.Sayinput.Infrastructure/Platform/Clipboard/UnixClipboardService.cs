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
            // 失败原因要能指导用户动手修：Linux 上几乎都是没装剪贴板工具。
            // 以前只报「系统剪贴板工具不可用」，用户不知道该装什么，面板也只能说“发送失败”。
            return Task.FromResult(new ClipboardWriteResult(ClipboardWriteState.Failed, null, UnavailableDetail()));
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

    private static string UnavailableDetail() => OperatingSystem.IsMacOS()
        ? "pbpaste / pbcopy 不可用。"
        : "系统剪贴板工具不可用：需要 wl-clipboard（wl-copy）或 xclip。";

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

    /// <summary>
    /// 起一个外部工具并等它结束。<see cref="Process.WaitForExit(int)"/> 超时返回 false 时继续读
    /// <see cref="Process.ExitCode"/> 会抛 <see cref="InvalidOperationException"/>，被外层 catch 吞掉后
    /// 表现成「失败」，于是「装了工具但进程常驻」会被误判成不可用。这里分开处理：
    /// 写入类工具（wl-copy / xclip）常驻持有所选内容，超时按成功算；读取类超时按失败算。
    /// </summary>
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
            if (!process.WaitForExit(2000))
            {
                if (read)
                {
                    TryKill(process);
                    return null;
                }

                // 写入后工具继续驻留是正常行为（它要持有 selection），不杀、也不当失败。
                return string.Empty;
            }

            return process.ExitCode == 0 ? output : null;
        }
        catch (Exception)
        {
            // 工具不存在、无权限、被沙箱拦下：统一按失败返回，由上层提示安装。
            return null;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // 进程已经退出，或平台拒绝结束进程：结果已经确定，忽略。
        }
    }
}
