using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

internal sealed partial class DBusClient : IDisposable
{
    private readonly Socket _socket;
    private readonly Queue<DBusSignal> _signals = new();
    private readonly byte[] _header = new byte[16];
    private uint _serial = 1;

    private DBusClient(Socket socket) => _socket = socket;

    public static DBusClient Connect()
    {
        var path = ResolvePath();
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Connect(new UnixDomainSocketEndPoint(path));
            var client = new DBusClient(socket);
            client.Authenticate();
            client.Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "Hello", "", []);
            return client;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public void Dispose() => _socket.Dispose();

    public void AddMatch(string rule)
    {
        var body = new DBusWriter();
        body.WriteString(rule);
        Call("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "AddMatch", "s", body.ToArray());
    }

    public byte[] Call(string destination, string path, string interfaceName, string member, string signature, byte[] body)
    {
        var serial = _serial++;
        Send(DBusWriter.Method(serial, destination, path, interfaceName, member, signature, body));
        while (true)
        {
            var message = Read();
            if (message.ReplySerial == serial && message.Type == 3)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(message.Error) ? "D-Bus 调用失败" : message.Error);
            }

            if (message.ReplySerial == serial && message.Type == 2)
            {
                return message.Signal.Body;
            }

            if (message.Type == 4)
            {
                _signals.Enqueue(message.Signal);
            }
        }
    }

    public bool TryTakeSignal(out DBusSignal signal)
    {
        while (_socket.Available > 0)
        {
            var message = Read();
            if (message.Type == 4)
            {
                _signals.Enqueue(message.Signal);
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

    private void Authenticate()
    {
        _socket.Send(new byte[] { 0 });
        SendAscii("AUTH EXTERNAL " + HexUid() + "\r\n");
        var reply = ReadAsciiLine();
        if (!reply.StartsWith("OK ", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("D-Bus 认证失败");
        }

        SendAscii("BEGIN\r\n");
    }

    private Incoming Read()
    {
        ReadExact(_header, _header.Length);
        var little = _header[0] == (byte)'l';
        var type = _header[1];
        var bodyLength = (int)ReadUInt32(_header, 4, little);
        _ = ReadUInt32(_header, 8, little);
        var fieldLength = (int)ReadUInt32(_header, 12, little);
        var fields = new byte[fieldLength];
        if (fieldLength > 0)
        {
            ReadExact(fields, fields.Length);
        }

        var consumed = 16 + fieldLength;
        var padded = (consumed + 7) & ~7;
        if (padded > consumed)
        {
            ReadExact(new byte[padded - consumed], padded - consumed);
        }

        var body = new byte[bodyLength];
        if (bodyLength > 0)
        {
            ReadExact(body, body.Length);
        }

        string? path = null;
        string? interfaceName = null;
        string? member = null;
        string? error = null;
        uint replySerial = 0;
        var offset = 0;
        while (offset < fields.Length)
        {
            offset = Align(offset, 8);
            if (offset >= fields.Length)
            {
                break;
            }

            var code = fields[offset++];
            if (!TryReadSignature(fields, ref offset, out var signature))
            {
                break;
            }

            if (signature is "s" or "o")
            {
                if (!TryReadString(fields, ref offset, little, out var text))
                {
                    break;
                }

                switch (code)
                {
                    case 1:
                        path = text;
                        break;
                    case 2:
                        interfaceName = text;
                        break;
                    case 3:
                        member = text;
                        break;
                    case 4:
                        error = text;
                        break;
                }
            }
            else if (signature == "u")
            {
                offset = Align(offset, 4);
                if (offset + 4 > fields.Length)
                {
                    break;
                }

                var value = ReadUInt32(fields, offset, little);
                offset += 4;
                if (code == 5)
                {
                    replySerial = value;
                }
            }
            else if (signature == "g")
            {
                if (offset >= fields.Length)
                {
                    break;
                }

                var length = fields[offset++];
                offset += length + 1;
            }
            else
            {
                break;
            }
        }

        return new Incoming(type, replySerial, error, new DBusSignal(path, interfaceName, member, body));
    }

    private void ReadExact(byte[] buffer, int length)
    {
        var read = 0;
        while (read < length)
        {
            var count = _socket.Receive(buffer, read, length - read, SocketFlags.None);
            if (count == 0)
            {
                throw new InvalidOperationException("D-Bus 连接已断开");
            }

            read += count;
        }
    }

    private void Send(byte[] buffer) => _socket.Send(buffer);

    private void SendAscii(string text) => _socket.Send(Encoding.ASCII.GetBytes(text));

    private string ReadAsciiLine()
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            ReadExact(one, 1);
            if (one[0] == (byte)'\n')
            {
                break;
            }

            if (one[0] != (byte)'\r')
            {
                bytes.Add(one[0]);
            }
        }

        return Encoding.ASCII.GetString(bytes.ToArray());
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
            throw new InvalidOperationException("找不到会话总线");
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

    private static int Align(int offset, int size) => (offset + size - 1) & ~(size - 1);

    private static uint ReadUInt32(byte[] buffer, int offset, bool little) =>
        little
            ? (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24))
            : (uint)((buffer[offset] << 24) | (buffer[offset + 1] << 16) | (buffer[offset + 2] << 8) | buffer[offset + 3]);

    private static bool TryReadSignature(byte[] buffer, ref int offset, out string signature)
    {
        signature = string.Empty;
        if (offset >= buffer.Length)
        {
            return false;
        }

        var length = buffer[offset++];
        if (offset + length >= buffer.Length)
        {
            return false;
        }

        signature = Encoding.ASCII.GetString(buffer, offset, length);
        offset += length + 1;
        return true;
    }

    private static bool TryReadString(byte[] buffer, ref int offset, bool little, out string text)
    {
        text = string.Empty;
        offset = Align(offset, 4);
        if (offset + 4 > buffer.Length)
        {
            return false;
        }

        var length = (int)ReadUInt32(buffer, offset, little);
        offset += 4;
        if (length < 0 || offset + length >= buffer.Length)
        {
            return false;
        }

        text = Encoding.UTF8.GetString(buffer, offset, length);
        offset += length + 1;
        return true;
    }

    private readonly record struct Incoming(byte Type, uint ReplySerial, string? Error, DBusSignal Signal);

    private static partial class Native
    {
        [LibraryImport("libc")]
        [SupportedOSPlatform("linux")]
        internal static partial uint getuid();
    }
}

