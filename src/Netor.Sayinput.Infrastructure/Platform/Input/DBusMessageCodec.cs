namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>一条 D-Bus 消息的解析结果。只留会话门户会用到的头部字段。</summary>
internal sealed record DBusMessage(
    byte Type,
    uint Serial,
    uint ReplySerial,
    string? Path,
    string? Interface,
    string? Member,
    string? Error,
    string? Signature,
    byte[] Body)
{
    public const byte MethodCall = 1;
    public const byte MethodReturn = 2;
    public const byte ErrorReply = 3;
    public const byte SignalMessage = 4;

    public bool IsError => Type == ErrorReply;

    public bool IsReturn => Type == MethodReturn;

    public bool IsSignal => Type == SignalMessage;
}

/// <summary>
/// 从字节流读一条完整消息。头部字段区、头部填充、消息体三段必须依次读满，
/// 不能「先看 socket 有多少可读再读」：本地套接字也会把一条消息拆成多段到达，
/// 按可读字节数判断会把半条消息当成一条解析。
/// </summary>
internal static class DBusMessageCodec
{
    private const int HeaderLength = 16;

    public static DBusMessage Read(Stream stream)
    {
        var header = ReadExact(stream, HeaderLength);
        if (header[0] != (byte)'l' && header[0] != (byte)'B')
        {
            throw new InvalidDataException("D-Bus 消息的字节序标记非法。");
        }

        var little = header[0] == (byte)'l';
        var bodyLength = checked((int)ReadUInt32(header, 4, little));
        var serial = ReadUInt32(header, 8, little);
        var fieldLength = checked((int)ReadUInt32(header, 12, little));

        var fields = ReadExact(stream, fieldLength);
        // 头部字段区结束后补 8 字节对齐，再是消息体。
        var consumed = HeaderLength + fieldLength;
        var padded = (consumed + 7) & ~7;
        if (padded > consumed)
        {
            _ = ReadExact(stream, padded - consumed);
        }

        var body = bodyLength > 0 ? ReadExact(stream, bodyLength) : [];

        string? path = null;
        string? interfaceName = null;
        string? member = null;
        string? error = null;
        string? signature = null;
        uint replySerial = 0;
        var offset = 0;
        while (offset < fields.Length)
        {
            offset = (offset + 7) & ~7;
            if (offset >= fields.Length)
            {
                break;
            }

            var code = fields[offset++];
            if (!TryReadSignature(fields, ref offset, out var fieldSignature))
            {
                break;
            }

            if (fieldSignature is "s" or "o")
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
            else if (fieldSignature == "u")
            {
                offset = (offset + 3) & ~3;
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
            else if (fieldSignature == "g")
            {
                if (!TryReadSignature(fields, ref offset, out var declared))
                {
                    break;
                }

                if (code == 8)
                {
                    signature = declared;
                }
            }
            else
            {
                break;
            }
        }

        return new DBusMessage(header[1], serial, replySerial, path, interfaceName, member, error, signature, body);
    }

    private static byte[] ReadExact(Stream stream, int length)
    {
        var buffer = new byte[length];
        var read = 0;
        while (read < length)
        {
            var count = stream.Read(buffer, read, length - read);
            if (count == 0)
            {
                throw new InvalidDataException("D-Bus 连接已断开。");
            }

            read += count;
        }

        return buffer;
    }

    private static uint ReadUInt32(byte[] buffer, int offset, bool little) =>
        little
            ? (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24))
            : (uint)((buffer[offset] << 24) | (buffer[offset + 1] << 16) | (buffer[offset + 2] << 8) | buffer[offset + 3]);

    /// <summary>签名是「1 字节长度 + ASCII + NUL」，不做额外对齐。</summary>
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

        signature = System.Text.Encoding.ASCII.GetString(buffer, offset, length);
        offset += length + 1;
        return true;
    }

    private static bool TryReadString(byte[] buffer, ref int offset, bool little, out string text)
    {
        text = string.Empty;
        offset = (offset + 3) & ~3;
        if (offset + 4 > buffer.Length)
        {
            return false;
        }

        var length = checked((int)ReadUInt32(buffer, offset, little));
        offset += 4;
        if (length < 0 || offset + length >= buffer.Length)
        {
            return false;
        }

        text = System.Text.Encoding.UTF8.GetString(buffer, offset, length);
        offset += length + 1;
        return true;
    }
}
