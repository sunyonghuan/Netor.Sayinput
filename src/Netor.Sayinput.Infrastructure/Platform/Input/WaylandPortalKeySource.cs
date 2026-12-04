using System.Linq;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Input;
/// <summary>
/// Wayland 通过 xdg-desktop-portal 的 GlobalShortcuts 收快捷键。
/// 本线程只把按下和松开写入队列。门户缺失或用户拒绝时降级，不抛到进程外。
/// </summary>
internal sealed class WaylandPortalKeySource : KeyEdgeSourceBase
{
    private readonly object _gate = new();
    private string[] _chord = [];
    private int _rebind = 1;
    private int _pressed;
    private int _stop;
    private int _disposed;
    private Thread? _thread;

    public override bool CanOpenPermissionSettings => true;

    public override void SetChord(IReadOnlyList<string> keys)
    {
        lock (_gate)
        {
            _chord = keys.Select(KeyName.Canonical).Where(static name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        }

        Interlocked.Exchange(ref _rebind, 1);
    }

    public override void OpenPermissionSettings() => Interlocked.Exchange(ref _rebind, 1);

    public override void Start()
    {
        if (_thread is not null)
        {
            return;
        }

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "sayinput-wayland-hotkey",
        };
        _thread.Start();
    }

    public override void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        Volatile.Write(ref _stop, 1);
        _thread?.Join(TimeSpan.FromSeconds(2));
    }

    private void Run()
    {
        DBusClient? bus = null;
        try
        {
            bus = DBusClient.Connect();
            bus.AddMatch("type='signal',interface='org.freedesktop.portal.GlobalShortcuts'");
            bus.AddMatch("type='signal',interface='org.freedesktop.portal.Request'");
            var created = bus.Call(
                "org.freedesktop.portal.Desktop",
                "/org/freedesktop/portal/desktop",
                "org.freedesktop.portal.GlobalShortcuts",
                "CreateSession",
                "a{sv}",
                EmptyOptions());
            var session = DBusWriter.ReadObjectPath(created.Body);
            if (session.Length == 0)
            {
                Fail("Wayland 门户没有返回会话");
                return;
            }

            while (Volatile.Read(ref _stop) == 0)
            {
                if (Interlocked.Exchange(ref _rebind, 0) == 1)
                {
                    Bind(bus, session);
                }

                if (!bus.TryTakeSignal(out var signal))
                {
                    Thread.Sleep(20);
                    continue;
                }

                if (signal.Member is "Activated")
                {
                    PublishChord(down: true);
                }
                else if (signal.Member is "Deactivated")
                {
                    PublishChord(down: false);
                }
                else if (signal.Member is "Response")
                {
                    ApplyResponse(DBusWriter.ResponseCode(signal.Body));
                }
            }
        }
        catch (Exception error)
        {
            Fail("Wayland 全局快捷键不可用：" + error.Message);
        }
        finally
        {
            bus?.Dispose();
        }
    }

    private void Bind(DBusClient bus, string session)
    {
        string trigger;
        lock (_gate)
        {
            trigger = PortalTrigger.Format(_chord);
        }

        _ = bus.Call(
            "org.freedesktop.portal.Desktop",
            "/org/freedesktop/portal/desktop",
            "org.freedesktop.portal.GlobalShortcuts",
            "BindShortcuts",
            "oa(sa{sv})sa{sv}",
            DBusWriter.BindShortcuts(session, trigger));
    }

    private void ApplyResponse(int code)
    {
        if (code == 0)
        {
            Availability = HotkeyAvailability.Ready;
            UnavailableReason = null;
            return;
        }

        Availability = code == 1 ? HotkeyAvailability.PermissionDenied : HotkeyAvailability.Failed;
        UnavailableReason = code == 1
            ? "Wayland 全局快捷键权限被拒绝。请改用面板操作，或再次打开权限。"
            : "Wayland 全局快捷键绑定失败";
    }

    private void PublishChord(bool down)
    {
        if (down)
        {
            if (Interlocked.Exchange(ref _pressed, 1) == 1)
            {
                return;
            }
        }
        else if (Interlocked.Exchange(ref _pressed, 0) == 0)
        {
            return;
        }

        string[] chord;
        lock (_gate)
        {
            chord = _chord;
        }

        var at = DateTimeOffset.UtcNow;
        foreach (var key in chord)
        {
            _ = Publish(new KeyEdge(key, down, at));
        }
    }

    private void Fail(string reason)
    {
        Availability = HotkeyAvailability.Unsupported;
        UnavailableReason = reason;
    }

    private static byte[] EmptyOptions()
    {
        var writer = new DBusWriter();
        writer.WriteEmptyArray();
        return writer.ToArray();
    }
}
