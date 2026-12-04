using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>
/// Linux 注入器：按会话类型选通道。
/// <list type="bullet">
/// <item>X11（或 Wayland 下同时有可用 DISPLAY）：XTest 合成 Ctrl+V，最轻量。</item>
/// <item>纯 Wayland：走 xdg-desktop-portal 的 RemoteDesktop，这是唯一能进原生 Wayland 窗口的通道。</item>
/// </list>
/// <para>
/// 必须区分「没有权限注入」与「找不到目标窗口」：报 TargetNotFound 会把用户引去查焦点，
/// 而真正原因往往是 Wayland 没有远程输入授权。
/// </para>
/// </summary>
internal sealed class LinuxTextInjector : ITextInjector
{
    private readonly WaylandTextInjector _portal;

    public LinuxTextInjector(WaylandTextInjector? portal = null) =>
        _portal = portal ?? new WaylandTextInjector();

    /// <summary>X11 与 Wayland 都靠剪贴板 + 粘贴快捷键，注入器自己不承载文本。</summary>
    public bool RequiresClipboardForDeferredPaste => true;

    /// <summary>Wayland 会话判定：有 WAYLAND_DISPLAY 或 XDG_SESSION_TYPE=wayland。</summary>
    internal static bool IsWaylandSession() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
        || string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 有 DISPLAY 就有 XWayland，能覆盖 X11 客户端；纯 Wayland 客户端收不到 XTest 事件。
    /// 因此先试门户，门户不可用且存在 DISPLAY 时再补一次 XTest。
    /// </summary>
    internal static bool CanUseX11() =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));

    public async Task<InjectResult> InjectAsync(
        string text,
        ClipboardWriteReceipt? clipboardReceipt,
        InjectOptions options,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsLinux())
        {
            return InjectResult.NotDispatched(InjectOutcome.SendInputFailed, "Linux injector unavailable.");
        }

        // 纯 Wayland 优先门户：XWayland 的 XTest 进不了原生 Wayland 窗口。
        if (IsWaylandSession())
        {
            var viaPortal = await _portal.InjectAsync(text, clipboardReceipt, options, ct).ConfigureAwait(false);
            if (viaPortal.Outcome == InjectOutcome.Succeeded)
            {
                return viaPortal;
            }

            // 门户失败但存在 XWayland 时再试一次：部分桌面把焦点窗口跑在 XWayland 里。
            if (!CanUseX11())
            {
                return viaPortal;
            }

            try
            {
                var viaX11 = SendChord(X11KeySender.ControlLeft, X11KeySender.V);
                return viaX11.Outcome == InjectOutcome.Succeeded ? viaX11 : viaPortal;
            }
            catch (DllNotFoundException)
            {
                // X11 库不在也正常：这里只是末次尝试，保留门户给出的原因更有指导性。
                return viaPortal;
            }
        }

        try
        {
            return SendChord(X11KeySender.ControlLeft, X11KeySender.V);
        }
        catch (DllNotFoundException)
        {
            return InjectResult.NotDispatched(
                InjectOutcome.SendInputFailed,
                "缺少 libX11/libXtst：请安装 libx11-6 与 libxtst6。");
        }
    }

    public Task<bool> SendEnterAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (IsWaylandSession())
        {
            return _portal.SendEnterAsync(ct);
        }

        using var sender = X11KeySender.TryOpen();
        return Task.FromResult(sender is not null && sender.Tap(X11KeySender.Return));
    }

    public Task SendBackspaceAsync(int count, CancellationToken ct)
    {
        if (IsWaylandSession())
        {
            return _portal.SendBackspaceAsync(count, ct);
        }

        using var sender = X11KeySender.TryOpen();
        if (sender is null)
        {
            return Task.CompletedTask;
        }

        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            sender.Tap(X11KeySender.BackSpace);
        }

        return Task.CompletedTask;
    }

    public Task<bool> ClickPermissionButtonAsync(string? windowTitle, CancellationToken ct)
    {
        _ = windowTitle;
        _ = ct;
        return Task.FromResult(false);
    }

    /// <summary>清掉门户的授权拒绝冷却，下一次注入会重新弹系统授权窗。</summary>
    public void ResetPortalAuthorization() => _portal.ResetAuthorization();

    private static InjectResult SendChord(uint modifier, uint key)
    {
        using var sender = X11KeySender.TryOpen();
        if (sender is null)
        {
            return InjectResult.NotDispatched(
                InjectOutcome.TargetNotFound,
                "没有可用的 X11 显示连接（DISPLAY 未设置或无法打开）。");
        }

        return sender.Chord(modifier, key)
            ? InjectResult.PasteDispatched
            : InjectResult.Unknown("Partial Ctrl+V dispatch.");
    }
}
