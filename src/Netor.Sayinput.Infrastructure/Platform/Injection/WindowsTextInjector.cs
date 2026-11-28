using System.Runtime.InteropServices;
using System.Text;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>
/// Windows 注入。先确认前台窗口，再发送 Ctrl+V。
/// SendInput 被接受只说明按键已入队，不能证明控件已经写入，因此成功路径仍是 Unknown。
/// </summary>
public sealed class WindowsTextInjector : ITextInjector
{
    private const ushort Control = 0x11;
    private const ushort V = 0x56;
    private const ushort Return = 0x0D;
    private const ushort Backspace = 0x08;
    private const uint Keyboard = 1;
    private const uint KeyUp = 2;

    public Task<InjectResult> InjectAsync(
        string text,
        ClipboardWriteReceipt? clipboardReceipt,
        InjectOptions options,
        CancellationToken ct)
    {
        _ = text;
        _ = clipboardReceipt;
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "Windows injector unavailable."));
        }

        var hwnd = GetForegroundWindow();
        if (hwnd == 0)
        {
            return Task.FromResult(InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "没有前台窗口。"));
        }

        if (!TitleMatches(hwnd, options.TargetWindowTitle))
        {
            return Task.FromResult(InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "前台窗口与目标不一致。"));
        }

        var sent = SendKey(Control, false) && SendKey(V, false) && SendKey(V, true) && SendKey(Control, true);
        return Task.FromResult(sent
            ? InjectResult.Unknown("SendInput accepted paste keystrokes; target delivery is not confirmable.")
            : InjectResult.NotDispatched(InjectOutcome.SendInputFailed, "SendInput failed."));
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
    {
        var input = new INPUT
        {
            type = Keyboard,
            U = new INPUTUNION { ki = new KEYBDINPUT { wVk = key, dwFlags = up ? KeyUp : 0 } },
        };
        return SendInput(1, [input], Marshal.SizeOf<INPUT>()) == 1;
    }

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
