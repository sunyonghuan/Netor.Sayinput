using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Input.Portal;

namespace Netor.Sayinput.Infrastructure.Platform.Injection;

/// <summary>
/// Wayland 注入：走 xdg-desktop-portal 的 RemoteDesktop 合成键盘事件。
/// <para>
/// 这是 Wayland 下唯一能真正落到原生 Wayland 应用输入框的通道。XTest 只能进 XWayland 客户端，
/// 对 GTK4/Qt6 Wayland 原生窗口完全无效，因此 Wayland 会话下优先用门户。
/// </para>
/// <para>
/// 授权弹窗只在第一次需要，结果会缓存：用户拒绝后继续每次注入都重试，等于每次都弹一次窗，
/// 那是骚扰而不是功能。拒绝后进入冷却，冷却期内只返回可操作的失败原因。
/// </para>
/// <para>
/// 门户不存在（没装 xdg-desktop-portal）与用户拒绝授权必须分成两种结果：
/// 前者无论等多久都不会成功，报「去授权」只会让用户白点；后者要的正是「去弹窗里允许」。
/// </para>
/// </summary>
internal sealed class WaylandTextInjector : ITextInjector
{
    /// <summary>授权失败后的冷却期，避免每次发送都重新弹窗。</summary>
    private static readonly TimeSpan DenialCooldown = TimeSpan.FromMinutes(10);

    private readonly Func<IPortalKeyboardSession> _sessionFactory;
    private readonly TimeProvider _time;
    private readonly object _gate = new();

    private IPortalKeyboardSession? _session;
    private DateTimeOffset _deniedUntil = DateTimeOffset.MinValue;
    private string? _denialReason;

    /// <summary>门户本身不支持远程输入：这是环境缺陷，不该提示用户去授权。</summary>
    private bool _unsupported;

    public WaylandTextInjector(Func<IPortalKeyboardSession>? sessionFactory = null, TimeProvider? time = null)
    {
        _sessionFactory = sessionFactory ?? (static () => new PortalRemoteDesktopSession());
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Wayland 没有「直接写入焦点窗口」的通道，必须先写剪贴板再合成粘贴。</summary>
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

        var session = EnsureSession(out var failure);
        if (session is null)
        {
            return Task.FromResult(InjectResult.NotDispatched(failure!.Value.Outcome, failure.Value.Reason));
        }

        try
        {
            session.TapChord(X11KeySender.ControlLeft, X11KeySender.V);
            return Task.FromResult(InjectResult.PasteDispatched);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 会话失效（门户重启、用户撤销共享）：关闭后交给下一次重建，本次按未派发处理。
            CloseSession();
            return Task.FromResult(InjectResult.NotDispatched(
                InjectOutcome.SendInputFailed,
                "Wayland 远程输入通道中断：" + error.Message));
        }
    }

    public Task<bool> SendEnterAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var session = EnsureSession(out _);
        if (session is null)
        {
            return Task.FromResult(false);
        }

        try
        {
            session.TapKeysym(X11KeySender.Return);
            return Task.FromResult(true);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CloseSession();
            return Task.FromResult(false);
        }
    }

    public Task SendBackspaceAsync(int count, CancellationToken ct)
    {
        var session = EnsureSession(out _);
        if (session is null)
        {
            return Task.CompletedTask;
        }

        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                session.TapKeysym(X11KeySender.BackSpace);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                CloseSession();
                return Task.CompletedTask;
            }
        }

        return Task.CompletedTask;
    }

    public Task<bool> ClickPermissionButtonAsync(string? windowTitle, CancellationToken ct)
    {
        // 门户的授权窗由桌面环境自己画，注入方点不到它。
        _ = windowTitle;
        _ = ct;
        return Task.FromResult(false);
    }

    /// <summary>清掉失败冷却，允许下一次注入重新尝试授权。设置页改配置或用户主动重试时调用。</summary>
    public void ResetAuthorization()
    {
        lock (_gate)
        {
            _deniedUntil = DateTimeOffset.MinValue;
            _denialReason = null;
            _unsupported = false;
        }
    }

    private IPortalKeyboardSession? EnsureSession(out (InjectOutcome Outcome, string Reason)? failure)
    {
        failure = null;
        lock (_gate)
        {
            if (_session is { IsOpen: true })
            {
                return _session;
            }

            var now = _time.GetUtcNow();
            if (now < _deniedUntil)
            {
                failure = (_unsupported ? InjectOutcome.SendInputFailed : InjectOutcome.PortalPermissionRequired, _denialReason ?? string.Empty);
                return null;
            }

            var session = _sessionFactory();
            try
            {
                session.Open(TimeSpan.FromMinutes(1));
                _session = session;
                _deniedUntil = DateTimeOffset.MinValue;
                _denialReason = null;
                _unsupported = false;
                return session;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                session.Dispose();
                _unsupported = error is PortalUnavailableException { Kind: PortalFailureKind.Unsupported };
                _deniedUntil = now + DenialCooldown;
                _denialReason = error.Message;
                failure = (_unsupported ? InjectOutcome.SendInputFailed : InjectOutcome.PortalPermissionRequired, error.Message);
                return null;
            }
        }
    }

    private void CloseSession()
    {
        lock (_gate)
        {
            _session?.Dispose();
            _session = null;
        }
    }
}
