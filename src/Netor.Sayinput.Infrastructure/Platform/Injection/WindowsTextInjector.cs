using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

public sealed class WindowsTextInjector : ITextInjector
{
    private const ushort Control = 0x11, V = 0x56, Return = 0x0D;
    private const uint Keyboard = 1, KeyUp = 2;

    public Task<InjectResult> InjectAsync(
        string text,
        ClipboardWriteReceipt? clipboardReceipt,
        InjectOptions options,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Task.FromResult(InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "Windows injector unavailable."));
        var sent = SendKey(Control, false) && SendKey(V, false) && SendKey(V, true) && SendKey(Control, true);
        return Task.FromResult(sent ? InjectResult.Unknown("SendInput accepted paste keystrokes; target delivery is not confirmable.") : InjectResult.NotDispatched(InjectOutcome.SendInputFailed, "SendInput failed."));
    }

    public Task<bool> SendEnterAsync(CancellationToken ct) => Task.FromResult(SendKey(Return, false) && SendKey(Return, true));

    public Task SendBackspaceAsync(int count, CancellationToken ct)
    {
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            SendKey(8, false);
            SendKey(8, true);
        }
        return Task.CompletedTask;
    }

    public Task<bool> ClickPermissionButtonAsync(string? windowTitle, CancellationToken ct) => Task.FromResult(false);

    private static bool SendKey(ushort key, bool up)
    {
        var input = new INPUT { type = Keyboard, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = key, dwFlags = up ? KeyUp : 0 } } };
        return SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>()) == 1;
    }

    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public INPUTUNION U; }
    [StructLayout(LayoutKind.Explicit)] struct INPUTUNION { [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nint dwExtraInfo; }
}
