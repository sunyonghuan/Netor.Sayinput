using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Netor.Sayinput.Infrastructure.Platform.Input.Portal;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>
/// 会话总线连接。只做「发方法调用、收回复与信号」三件事，不含任何业务语义。
/// 读消息一律按完整消息读：本地套接字也会把一条消息拆成多段到达，
/// 按可读字节数判断会把半条消息当成一条解析。
/// </summary>
internal sealed partial class DBusClient : IDisposable
{
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly Queue<DBusSignal> _signals = new();
    private uint _serial = 1;
    private readonly StringBuilder _lineBuffer = new();

    private DBusClient(Socket socket)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: false);
    }

    /// <summary>
    /// 本连接的唯一名（<c>:1.42</c> 形式）。门户的请求对象路径由「发送方唯一名 + 句柄」拼成，
    /// 拿不到它就收不到 Response 信号，因此 Hello 的返回值必须留着。
    /// </summary>
    public string UniqueName { get; private set; } = string.Empty;

    public static DBusClient Connect()
    {
        var path = ResolvePath();
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Connect(new UnixDomainSocketEndPoint(path));
            var client = new DBusClient(socket);
            client.Authenticate();
            var hello = client.Call(
                "org.freedesktop.DBus",
                "/org/freedesktop/DBus",
                "org.freedesktop.DBus",
                "Hello",
                string.Empty,
                []);
            client.UniqueName = new DBusReader(hello.Body).ReadString();
            return client;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>把「唯一名 + 句柄」拼成门户请求对象路径，用于等待 Response。</summary>
    public string RequestPath(string handleToken)
    {
        var name = UniqueName.Length > 0 ? UniqueName : ":1.0";
        var sender = name[0] == ':' ? name[1..] : name;
        return "/org/freedesktop/portal/desktop/request/" + sender.Replace('.', '_') + "/" + handleToken;
    }

    public void Dispose()
    {
        _stream.Dispose();
        _socket.Dispose();
    }

    public void AddMatch(string rule)
    {
        var body = new DBusWriter();
        body.WriteString(rule);
        _ = Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "AddMatch", "s", body.ToArray());
    }

    /// <summary>同步方法调用。超时按「门户没在回」处理，抛异常由调用方转成用户可读文案。</summary>
    public DBusMessage Call(
        string destination,
        string path,
        string interfaceName,
        string member,
        string signature,
        byte[] body,
        TimeSpan? timeout = null)
    {
        var serial = _serial++;
        Send(DBusWriter.Method(serial, destination, path, interfaceName, member, signature, body));
        var deadline = Environment.TickCount64 + (long)(timeout ?? TimeSpan.FromSeconds(20)).TotalMilliseconds;
        while (true)
        {
            var message = ReadMessage(deadline);
            if (message.IsError && message.ReplySerial == serial)
            {
                throw Classify(message.Error, member);
            }

            if (message.IsReturn && message.ReplySerial == serial)
            {
                return message;
            }

            if (message.IsSignal)
            {
                _signals.Enqueue(new DBusSignal(message.Path, message.Interface, message.Member, message.Body));
            }
        }
    }

    /// <summary>
    /// 把总线错误映射成可区分的原因。<c>ServiceUnknown</c> 表示根本没有门户，
    /// <c>UnknownMethod</c> 表示门户版本太老没这个接口：两者都是「系统不支持」，
    /// 不是「用户没授权」也不该当成可重试的网络故障。
    /// </summary>
    private static PortalUnavailableException Classify(string? error, string member)
    {
        var detail = string.IsNullOrWhiteSpace(error) ? member : error;
        if (detail.Contains("ServiceUnknown", StringComparison.Ordinal))
        {
            return new PortalUnavailableException(
                PortalFailureKind.Unsupported,
                "没有找到 xdg-desktop-portal：请安装并启用 xdg-desktop-portal 与对应桌面的后端。");
        }

        if (detail.Contains("UnknownMethod", StringComparison.Ordinal)
            || detail.Contains("UnknownInterface", StringComparison.Ordinal)
            || detail.Contains("UnknownObject", StringComparison.Ordinal))
        {
            return new PortalUnavailableException(
                PortalFailureKind.Unsupported,
                "当前桌面门户不支持远程输入（需要 xdg-desktop-portal 的 RemoteDesktop 接口）。");
        }

        return new PortalUnavailableException(PortalFailureKind.Unavailable, "门户调用失败：" + detail);
    }

    /// <summary>
    /// 等一条指定路径的 Response 信号。门户方法立即返回请求句柄，真正的授权结果随后异步到达，
    /// 因此不能只看方法返回值。
    /// </summary>
    /// 等一条指定路径的 Response 信号。门户方法立即返回请求句柄，真正的授权结果随后异步到达，
    /// 因此不能只看方法返回值。
    /// </summary>
    public PortalResponse WaitResponse(string requestPath, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            DrainSignals(requestPath, out var response);
            if (response is { } found)
            {
                return found;
            }

            if (Environment.TickCount64 >= deadline)
            {
                throw new PortalUnavailableException(PortalFailureKind.Unavailable, "等待门户授权结果超时。");
            }

            DBusMessage message;
            try
            {
                message = ReadMessage(deadline);
            }
            catch (TimeoutException)
            {
                throw new PortalUnavailableException(PortalFailureKind.Unavailable, "等待门户授权结果超时。");
            }

            if (message.IsSignal)
            {
                _signals.Enqueue(new DBusSignal(message.Path, message.Interface, message.Member, message.Body));
            }
        }
    }

    /// <summary>非阻塞取一条已缓存的信号。按键轮询循环用它，读不到就继续等。</summary>
    public bool TryTakeSignal(out DBusSignal signal)
    {
        if (_signals.Count == 0 && (_stream.DataAvailable || _socket.Available > 0))
        {
            var message = DBusMessageCodec.Read(_stream);
            if (message.IsSignal)
            {
                _signals.Enqueue(new DBusSignal(message.Path, message.Interface, message.Member, message.Body));
            }
        }

        if (_signals.Count == 0)
        {
            signal = default;
            return false;
        }

        signal = _signals.Dequeue();
        return true;
    }

    private void DrainSignals(string requestPath, out PortalResponse? response)
    {
        response = null;
        while (_signals.Count > 0)
        {
            var signal = _signals.Peek();
            if (signal.Member != "Response" || (requestPath.Length > 0 && signal.Path != requestPath))
            {
                _signals.Dequeue();
                continue;
            }

            _signals.Dequeue();
            if (response is not null)
            {
                continue;
            }

            var reader = new DBusReader(signal.Body);
            var code = reader.ReadInt32();
            IReadOnlyList<DBusVariant> results = reader.AtEnd ? [] : reader.ReadVariants();
            response = new PortalResponse(code, results);
        }
    }

    /// <summary>
    /// 等到有数据可读再解一条完整消息。单次 Poll 只等一小段，循环到总超时为止：
    /// 用一次 Poll 的等待时长当「总超时」会把 5 秒授权等待压成 100 毫秒，
    /// 用户还没看到弹窗就被判定超时。
    /// </summary>
    private DBusMessage ReadMessage(long deadlineTickCount)
    {
        while (!_stream.DataAvailable && _socket.Available == 0)
        {
            var remaining = deadlineTickCount - Environment.TickCount64;
            if (remaining <= 0)
            {
                throw new TimeoutException("D-Bus 读取超时。");
            }

            var waitMicros = (int)Math.Min(remaining, 100) * 1000;
            _ = _socket.Poll(waitMicros, SelectMode.SelectRead);
        }

        return DBusMessageCodec.Read(_stream);
    }

    private void Authenticate()
    {
        _socket.Send([0]);
        SendAscii("AUTH EXTERNAL " + HexUid() + "\r\n");
        var reply = ReadAsciiLine();
        if (!reply.StartsWith("OK ", StringComparison.Ordinal))
        {
            throw new PortalUnavailableException(PortalFailureKind.Unavailable, "D-Bus 认证失败：" + reply);
        }

        SendAscii("BEGIN\r\n");
    }

    private void Send(byte[] buffer) => _socket.Send(buffer);

    private void SendAscii(string text) => _socket.Send(Encoding.ASCII.GetBytes(text));

    private string ReadAsciiLine()
    {
        while (true)
        {
            var text = _lineBuffer.ToString();
            var index = text.IndexOf('\n', StringComparison.Ordinal);
            if (index >= 0)
            {
                _lineBuffer.Clear();
                _lineBuffer.Append(text[(index + 1)..]);
                return text[..index].TrimEnd('\r');
            }

            var one = new byte[1];
            var read = _socket.Receive(one, 1, SocketFlags.None);
            if (read == 0)
            {
                throw new PortalUnavailableException(PortalFailureKind.Unavailable, "D-Bus 连接已断开。");
            }

            _lineBuffer.Append((char)one[0]);
        }
    }

    private static string ResolvePath()
    {
        var address = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        if (!string.IsNullOrWhiteSpace(address))
        {
            foreach (var part in address.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                const string prefix = "unix:path=";
                if (part.StartsWith(prefix, StringComparison.Ordinal) && part.Length > prefix.Length)
                {
                    return part[prefix.Length..];
                }
            }
        }

        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrWhiteSpace(runtime))
        {
            throw new PortalUnavailableException(PortalFailureKind.Unsupported, "找不到会话总线：XDG_RUNTIME_DIR 未设置。");
        }

        return Path.Combine(runtime, "bus");
    }

    private static string HexUid()
    {
        var uid = OperatingSystem.IsLinux() ? LinuxUid() : 0u;
        return Convert.ToHexString(Encoding.ASCII.GetBytes(uid.ToString()));
    }

    [SupportedOSPlatform("linux")]
    private static uint LinuxUid() => Native.getuid();

    private static partial class Native
    {
        [LibraryImport("libc")]
        [SupportedOSPlatform("linux")]
        internal static partial uint getuid();
    }
}
