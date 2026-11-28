using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>macOS 用 Command+V 粘贴。事件已投递仍不能确认控件写入。</summary>
public sealed partial class MacTextInjector : ITextInjector
{
    private const ushort Command = 0x37;
    private const ushort KeyV = 0x09;
    private const ushort Return = 0x24;
    private const ushort Delete = 0x33;
    private const uint AnnotatedSession = 0;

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
        if (!OperatingSystem.IsMacOS())
        {
            return Task.FromResult(InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "macOS injector unavailable."));
        }

        var sent = Chord(Command, KeyV);
        return Task.FromResult(sent
            ? InjectResult.Unknown("CGEvent posted Command+V; target delivery is not confirmable.")
            : InjectResult.NotDispatched(InjectOutcome.SendInputFailed, "CGEvent failed."));
    }

    public Task<bool> SendEnterAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Tap(Return));
    }

    public Task SendBackspaceAsync(int count, CancellationToken ct)
    {
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            Tap(Delete);
        }

        return Task.CompletedTask;
    }

    public Task<bool> ClickPermissionButtonAsync(string? windowTitle, CancellationToken ct)
    {
        _ = windowTitle;
        _ = ct;
        return Task.FromResult(false);
    }

    private static bool Chord(ushort modifier, ushort key)
    {
        return Tap(modifier) && Tap(key) && Release(key) && Release(modifier);
    }

    private static bool Tap(ushort key) => Post(key, true);

    private static bool Release(ushort key) => Post(key, false);

    private static bool Post(ushort key, bool down)
    {
        var evt = CGEventCreateKeyboardEvent(0, key, down ? (byte)1 : (byte)0);
        if (evt == 0)
        {
            return false;
        }

        CGEventPost(AnnotatedSession, evt);
        CFRelease(evt);
        return true;
    }

    [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static partial nint CGEventCreateKeyboardEvent(nint source, ushort key, byte down);

    [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static partial void CGEventPost(uint tap, nint evt);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial void CFRelease(nint value);
}
