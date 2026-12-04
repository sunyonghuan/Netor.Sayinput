namespace Netor.Sayinput.Infrastructure.Platform.Input.Portal;

/// <summary>
/// xdg-desktop-portal 的 RemoteDesktop 客户端：它会向用户弹出一次「共享屏幕/允许远程输入」授权，
/// 授权后本进程可以合成键盘事件，这是 Wayland 下唯一不依赖 XWayland 的注入通道。
/// <para>
/// 关键约束（踩过才知道的部分）：
/// </para>
/// <list type="bullet">
/// <item>门户方法立即返回请求句柄，授权结果通过 <c>Request.Response</c> 信号异步到达，
/// 必须按 <c>UniqueName + handle_token</c> 拼出对象路径再等信号，不能只看返回值。</item>
/// <item>会话是三段式：CreateSession → SelectDevices → Start。少了 SelectDevices，
/// Start 会因为没有选设备而失败。</item>
/// <item>合成按键必须成对 <c>state=1</c> / <c>state=0</c>；只发按下不发抬起，目标窗口会一直认为键按着。</item>
/// </list>
/// <para>
/// 门户版本低于 2 时不支持 NotifyKeyboardKeysym，直接报不支持，让上层退回复制粘贴。
/// </para>
/// </summary>
internal sealed class PortalRemoteDesktopSession : IPortalKeyboardSession
{
    /// <summary>键盘设备位掩码（门户 RemoteDesktop 设备类型定义）。</summary>
    private const uint KeyboardDeviceType = 1;

    private const string Service = "org.freedesktop.portal.Desktop";
    private const string ObjectPath = "/org/freedesktop/portal/desktop";
    private const string RemoteDesktop = "org.freedesktop.portal.RemoteDesktop";
    private const string RequestInterface = "org.freedesktop.portal.Request";

    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(20);

    private readonly object _gate = new();
    private DBusClient? _bus;
    private string? _sessionPath;

    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return _sessionPath is not null;
            }
        }
    }

    /// <summary>
    /// 建立会话并等待用户授权。首次调用会弹系统授权窗口，用户拒绝时抛
    /// <see cref="PortalUnavailableException"/>，消息里写明是被取消。
    /// </summary>
    public void Open(TimeSpan authorizationTimeout)
    {
        lock (_gate)
        {
            if (_sessionPath is not null)
            {
                return;
            }

            var bus = DBusClient.Connect();
            try
            {
                bus.AddMatch("type='signal',interface='" + RequestInterface + "'");
                var session = CreateSession(bus, authorizationTimeout);
                SelectDevices(bus, session);
                var granted = Start(bus, session, authorizationTimeout);
                if (!granted)
                {
                    throw new PortalUnavailableException(PortalFailureKind.PermissionRequired, "远程输入授权没有生效。");
                }

                _bus = bus;
                _sessionPath = session;
            }
            catch
            {
                bus.Dispose();
                throw;
            }
        }
    }

    /// <summary>合成一次按键（按下 + 抬起）。X11 键码是 keysym，不是 keycode。</summary>
    public void TapKeysym(uint keysym)
    {
        PressKeysym(keysym, pressed: true);
        PressKeysym(keysym, pressed: false);
    }

    /// <summary>按住或抬起一个 keysym。</summary>
    public void PressKeysym(uint keysym, bool pressed)
    {
        var session = RequireSession();
        var bus = _bus ?? throw new PortalUnavailableException(PortalFailureKind.Unavailable, "远程输入会话未建立。");
        _ = bus.Call(
            Service,
            ObjectPath,
            RemoteDesktop,
            "NotifyKeyboardKeysym",
            "oa{sv}",
            DBusWriter.NotifyKeyboardKeysym(session, pressed, keysym),
            CallTimeout);
    }

    /// <summary>同时按下修饰键与主键，然后按反序抬起，等价于一次 Ctrl+V。</summary>
    public void TapChord(uint modifierKeysym, uint keysym)
    {
        var session = RequireSession();
        var bus = _bus ?? throw new PortalUnavailableException(PortalFailureKind.Unavailable, "远程输入会话未建立。");
        PressKeysym(modifierKeysym, pressed: true);
        try
        {
            _ = bus.Call(
                Service,
                ObjectPath,
                RemoteDesktop,
                "NotifyKeyboardKeysym",
                "oa{sv}",
                DBusWriter.NotifyKeyboardKeysym(session, pressed: true, keysym),
                CallTimeout);
            _ = bus.Call(
                Service,
                ObjectPath,
                RemoteDesktop,
                "NotifyKeyboardKeysym",
                "oa{sv}",
                DBusWriter.NotifyKeyboardKeysym(session, pressed: false, keysym),
                CallTimeout);
        }
        finally
        {
            // 修饰键必须无论如何都抬起，否则目标窗口会一直认为 Ctrl 按着。
            PressKeysym(modifierKeysym, pressed: false);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _bus?.Dispose();
            _bus = null;
            _sessionPath = null;
        }
    }

    private string RequireSession()
    {
        lock (_gate)
        {
            return _sessionPath ?? throw new PortalUnavailableException(PortalFailureKind.Unavailable, "远程输入会话未建立。");
        }
    }

    private static string CreateSession(DBusClient bus, TimeSpan timeout)
    {
        var token = NewToken("create");
        var requestPath = bus.RequestPath(token);
        var returned = bus.Call(
            Service,
            ObjectPath,
            RemoteDesktop,
            "CreateSession",
            "a{sv}",
            DBusWriter.CreateSessionOptions(token, NewToken("session")),
            CallTimeout);
        var handle = new DBusReader(returned.Body).ReadString();
        var response = bus.WaitResponse(requestPath.Length > 0 ? requestPath : handle, timeout);
        if (!response.IsSuccess)
        {
            throw new PortalUnavailableException(PortalFailureKind.PermissionRequired, "创建远程输入会话失败：" + response.Describe() + "。");
        }

        var session = response.GetString("session_handle");
        if (string.IsNullOrEmpty(session))
        {
            // 部分门户版本把会话句柄放在方法返回值里。
            var fromCall = DBusWriter.ReadObjectPath(returned.Body);
            session = fromCall.Length > 0 ? fromCall : response.GetString("handle");
        }

        return string.IsNullOrEmpty(session)
            ? throw new PortalUnavailableException(PortalFailureKind.Unavailable, "门户没有返回远程输入会话。")
            : session;
    }

    private static void SelectDevices(DBusClient bus, string session)
    {
        _ = bus.Call(
            Service,
            ObjectPath,
            RemoteDesktop,
            "SelectDevices",
            "oa{sv}",
            DBusWriter.SelectDevices(session, KeyboardDeviceType),
            CallTimeout);
    }

    /// <summary>Start 触发授权。返回 true 表示用户已允许，false 表示被取消或失败。</summary>
    private static bool Start(DBusClient bus, string session, TimeSpan timeout)
    {
        var token = NewToken("start");
        var requestPath = bus.RequestPath(token);
        var returned = bus.Call(
            Service,
            ObjectPath,
            RemoteDesktop,
            "Start",
            "osa{sv}",
            DBusWriter.Start(session, string.Empty, token),
            CallTimeout);
        var handle = new DBusReader(returned.Body).ReadString();
        var response = bus.WaitResponse(requestPath.Length > 0 ? requestPath : handle, timeout);
        if (response.IsSuccess)
        {
            return true;
        }

        throw new PortalUnavailableException(
            PortalFailureKind.PermissionRequired,
            response.Code == 1
                ? "远程输入授权被取消。Wayland 下需要在系统弹窗里允许「远程输入」才能自动粘贴。"
                : "远程输入授权失败：" + response.Describe() + "。");
    }

    private static string NewToken(string prefix) =>
        prefix + "_" + Guid.NewGuid().ToString("N")[..12];
}
