using System.Runtime.InteropServices;
using System.Text;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>
/// Windows 注入。先确认前台窗口，再发送 Ctrl+V。
/// 仅在同一原生编辑框中读回预期的完整文本变化时确认投递。
/// </summary>
public sealed class WindowsTextInjector : ITextInjector
{
    private const ushort Control = 0x11;
    private const ushort V = 0x56;
    private const ushort Return = 0x0D;
    private const ushort Backspace = 0x08;
    private const uint Keyboard = 1;
    private const uint KeyUp = 2;

    public async Task<InjectResult> InjectAsync(
        string text,
        ClipboardWriteReceipt? clipboardReceipt,
        InjectOptions options,
        CancellationToken ct)
    {
        _ = clipboardReceipt;
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            return InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "Windows injector unavailable.");
        }

        var hwnd = GetForegroundWindow();
        if (hwnd == 0)
        {
            return InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "没有前台窗口。");
        }

        var target = WindowsEditTarget.Capture(hwnd);
        if (target.IsSelf)
            return InjectResult.NotDispatched(InjectOutcome.TargetIsSelf);

        if (!TitleMatches(hwnd, options.TargetWindowTitle))
        {
            return InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "前台窗口与目标不一致。");
        }

        var expected = target.ExpectedAfterPaste(text);
        target.CanRead(out var password);
        if (password || !target.IsCurrent || target.Focus == 0 || target.Process == 0)
            return InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "目标不可用。");

        ct.ThrowIfCancellationRequested();
        INPUT[] paste = [Key(Control, false), Key(V, false), Key(V, true), Key(Control, true)];
        var sent = SendInput((uint)paste.Length, paste, Marshal.SizeOf<INPUT>());
        if (sent == 0)
            return InjectResult.NotDispatched(InjectOutcome.SendInputFailed,
                $"SendInput failed (Win32 {Marshal.GetLastWin32Error()}).");

        if (sent < paste.Length)
        {
            if (sent == 2) SendKey(V, true);
            SendKey(Control, true);
        }
        else if (expected != null)
        {
            return await VerifyAsync(expected, target.ReadText, ct).ConfigureAwait(false);
        }
        return InjectResult.Unknown($"SendInput accepted {sent} of {paste.Length} paste events.");
    }

    internal static async Task<InjectResult> VerifyAsync(string expected, Func<string?> read, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 5 && !ct.IsCancellationRequested; attempt++)
        {
            var actual = read();
            if (actual == null || ct.IsCancellationRequested) break;
            if (actual == expected) return InjectResult.Success;
            if (attempt < 4) await Task.Delay(20).ConfigureAwait(false);
        }
        return InjectResult.Unknown();
    }

    public Task<bool> SendEnterAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(SendKey(Return, false) && SendKey(Return, true));
    }

    public Task SendBackspaceAsync(int count, CancellationToken ct)
    {
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            SendKey(Backspace, false);
            SendKey(Backspace, true);
        }

        return Task.CompletedTask;
    }

    public Task<bool> ClickPermissionButtonAsync(string? windowTitle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(false);
        }

        var root = GetForegroundWindow();
        if (root == 0 || !TitleMatches(root, windowTitle))
        {
            return Task.FromResult(false);
        }

        var found = new ButtonSearch();
        var handle = GCHandle.Alloc(found);
        try
        {
            EnumChildWindows(root, Callback, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        if (found.Button == 0)
        {
            return Task.FromResult(false);
        }

        PostMessage(found.Button, 0x0201, 1, 0);
        PostMessage(found.Button, 0x0202, 0, 0);
        return Task.FromResult(true);
    }

    private static bool TitleMatches(nint hwnd, string? expected)
    {
        if (string.IsNullOrWhiteSpace(expected))
        {
            return true;
        }

        var buffer = new StringBuilder(512);
        _ = GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString().Contains(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SendKey(ushort key, bool up)
        => SendInput(1, [Key(key, up)], Marshal.SizeOf<INPUT>()) == 1;

    private static INPUT Key(ushort key, bool up) => new()
    {
        type = Keyboard,
        U = new INPUTUNION { ki = new KEYBDINPUT { wVk = key, dwFlags = up ? KeyUp : 0 } },
    };

    private static bool Callback(nint hwnd, nint state)
    {
        var search = (ButtonSearch)GCHandle.FromIntPtr(state).Target!;
        var buffer = new StringBuilder(256);
        _ = GetWindowText(hwnd, buffer, buffer.Capacity);
        var text = buffer.ToString();
        if (text is "总是允许" or "始终允许" or "允许" or "Always Allow" or "Allow")
        {
            search.Button = hwnd;
            return false;
        }

        return true;
    }

    private sealed class ButtonSearch
    {
        public nint Button { get; set; }
    }

    private delegate bool EnumProc(nint hwnd, nint state);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(nint parent, EnumProc callback, nint state);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern int PostMessage(nint hwnd, uint message, nint wparam, nint lparam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)]
        public KEYBDINPUT ki;
        [FieldOffset(0)]
        public MOUSEINPUT mi;
    }

    // Native INPUT includes the larger mouse variant even for keyboard events.
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }
}
