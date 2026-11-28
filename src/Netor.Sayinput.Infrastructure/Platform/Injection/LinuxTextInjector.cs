using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>X11 用 XTest 发送 Ctrl+V。Wayland 没有显示连接时返回未派发，交给复制降级。</summary>
public sealed partial class LinuxTextInjector : ITextInjector
{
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
            return Task.FromResult(InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "Linux injector unavailable."));
        }

        var sent = SendChord(0xffe3, 0x0076);
        return Task.FromResult(sent
            ? InjectResult.Unknown("XTest posted Ctrl+V; target delivery is not confirmable.")
            : InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "没有 X11 显示，不能自动粘贴。"));
    }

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

    private static bool SendChord(uint modifier, uint key) =>
        SendTap(modifier) && SendTap(key) && SendRelease(key) && SendRelease(modifier);

    private static bool SendTap(uint keysym) => Send(keysym, 1) && Send(keysym, 0);

    private static bool SendRelease(uint keysym) => Send(keysym, 0);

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
