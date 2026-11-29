using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>macOS 用 Command+V 粘贴。事件已投递仍不能确认控件写入。</summary>
public sealed partial class MacTextInjector : ITextInjector
{
    public bool RequiresClipboardForDeferredPaste => true;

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

        if (CGPreflightPostEventAccess() == 0)
            return Task.FromResult(InjectResult.NotDispatched(InjectOutcome.SendInputFailed, "Keyboard event permission unavailable."));

        var sent = Chord(Command, KeyV);
        return Task.FromResult(sent
            ? InjectResult.PasteDispatched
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
        // Allocate all four events before posting to avoid a partially dispatched chord.
        nint[] events = [Create(modifier, true), Create(key, true), Create(key, false), Create(modifier, false)];
        try
        {
            if (Array.IndexOf(events, (nint)0) >= 0) return false;
            const ulong commandFlag = 1UL << 20;
            for (var i = 0; i < events.Length; i++)
            {
                CGEventSetFlags(events[i], i < 3 ? commandFlag : 0);
                CGEventPost(AnnotatedSession, events[i]);
            }
            return true;
        }
        finally
        {
            foreach (var evt in events)
                if (evt != 0) CFRelease(evt);
        }
    }

    private static bool Tap(ushort key) => Post(key, true);

    private static nint Create(ushort key, bool down) => CGEventCreateKeyboardEvent(0, key, down ? (byte)1 : (byte)0);

    [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static partial void CGEventSetFlags(nint evt, ulong flags);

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
    private static partial byte CGPreflightPostEventAccess();

    [LibraryImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    private static partial void CGEventPost(uint tap, nint evt);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial void CFRelease(nint value);
}
