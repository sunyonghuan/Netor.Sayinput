using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>X11 用 XTest 发送 Ctrl+V。Wayland 没有显示连接时返回未派发，交给复制降级。</summary>
public sealed partial class LinuxTextInjector : ITextInjector
{
    public bool RequiresClipboardForDeferredPaste => true;

    public Task<InjectResult> InjectAsync(
        string text,
        ClipboardWriteReceipt? clipboardReceipt,
        InjectOptions options,
        CancellationToken ct)
    {
        _ = text;
        _ = clipboardReceipt;
        _ = options;
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsLinux())
        {
            return Task.FromResult(InjectResult.NotDispatched(InjectOutcome.SendInputFailed, "Linux injector unavailable."));
        }

        if (IsWaylandSession())
        {
            // 语义必须准确：这里不是「找不到目标窗口」，而是「无法注入」。
            // 报 TargetNotFound 会把用户引去查焦点，而真正的原因是 Wayland 禁止合成按键，
            // 面板于是显示“找不到目标输入框”，与实际原因完全不一致。
            return Task.FromResult(InjectResult.NotDispatched(
                InjectOutcome.SendInputFailed,
                "Wayland session: key injection is not permitted without a portal/libei session."));
        }

        try
        {
            return Task.FromResult(SendChord(0xffe3, 0x0076));
        }
        catch (DllNotFoundException)
        {
            return Task.FromResult(InjectResult.NotDispatched(InjectOutcome.SendInputFailed, "X11 keyboard library unavailable."));
        }
    }

    /// <summary>Wayland 会话判定：有 WAYLAND_DISPLAY 或 XDG_SESSION_TYPE=wayland。</summary>
    private static bool IsWaylandSession() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
        || string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase);

    public Task<bool> SendEnterAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(SendTap(0xff0d));
    }

    public Task SendBackspaceAsync(int count, CancellationToken ct)
    {
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            SendTap(0xff08);
        }

        return Task.CompletedTask;
    }

    public Task<bool> ClickPermissionButtonAsync(string? windowTitle, CancellationToken ct)
    {
        _ = windowTitle;
        _ = ct;
        return Task.FromResult(false);
    }

    private static InjectResult SendChord(uint modifier, uint key)
    {
        var display = XOpenDisplay(0);
        if (display == 0) return InjectResult.NotDispatched(InjectOutcome.TargetNotFound);
        try
        {
            var ctrl = XKeysymToKeycode(display, modifier);
            var v = XKeysymToKeycode(display, key);
            if (ctrl == 0 || v == 0 || XTestFakeKeyEvent(display, ctrl, 1, 0) == 0)
                return InjectResult.NotDispatched(InjectOutcome.SendInputFailed);
            var keyDown = XTestFakeKeyEvent(display, v, 1, 0) != 0;
            var keyUp = !keyDown || XTestFakeKeyEvent(display, v, 0, 0) != 0;
            var ctrlUp = XTestFakeKeyEvent(display, ctrl, 0, 0) != 0;
            XFlush(display);
            return keyDown && keyUp && ctrlUp ? InjectResult.PasteDispatched : InjectResult.Unknown("Partial Ctrl+V dispatch.");
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    private static bool SendTap(uint keysym) => Send(keysym, 1) && Send(keysym, 0);

    private static bool Send(uint keysym, int press)
    {
        var display = XOpenDisplay(0);
        if (display == 0)
        {
            return false;
        }

        try
        {
            var code = XKeysymToKeycode(display, keysym);
            if (code == 0)
            {
                return false;
            }

            XTestFakeKeyEvent(display, code, press, 0);
            XFlush(display);
            return true;
        }
        finally
        {
            XCloseDisplay(display);
        }
    }

    [LibraryImport("libX11.so.6")]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport("libX11.so.6")]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial int XFlush(nint display);

    [LibraryImport("libX11.so.6")]
    private static partial byte XKeysymToKeycode(nint display, uint keysym);

    [LibraryImport("libXtst.so.6")]
    private static partial int XTestFakeKeyEvent(nint display, uint keycode, int isPress, ulong delay);
}
