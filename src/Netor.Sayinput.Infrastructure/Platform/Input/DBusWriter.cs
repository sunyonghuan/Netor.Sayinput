using System.Text;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

internal readonly record struct DBusSignal(string? Path, string? Interface, string? Member, byte[] Body);

/// <summary>按小端把会话门户要用的消息写成字节。对齐相对消息体起点，消息体本身按 8 字节对齐。</summary>
internal sealed class DBusWriter
{
    private readonly List<byte> _bytes = new();

    public static byte[] Method(uint serial, string destination, string path, string interfaceName, string member, string signature, byte[] body)
    {
        var fields = new DBusWriter();
        fields.Field(1, "o", path);
        fields.Field(6, "s", destination);
        fields.Field(2, "s", interfaceName);
        fields.Field(3, "s", member);
        if (signature.Length > 0)
        {
            fields.Field(8, "g", signature);
        }

        var header = new DBusWriter();
        header._bytes.Add((byte)'l');
        header._bytes.Add(1);
        header._bytes.Add(0);
        header._bytes.Add(1);
        header.WriteUInt32((uint)body.Length);
        header.WriteUInt32(serial);
        var fieldBytes = fields.ToArray();
        header.WriteUInt32((uint)fieldBytes.Length);
        header._bytes.AddRange(fieldBytes);
        header.Align(8);
        header._bytes.AddRange(body);
        return header.ToArray();
    }

    public static byte[] BindShortcuts(string session, string trigger)
    {
        var body = new DBusWriter();
        body.WriteString(session);
        body.WriteShortcuts("ptt", "按住说话", trigger);
        body.WriteString(string.Empty);
        body.WriteEmptyArray();
        return body.ToArray();
    }

    public static string ReadObjectPath(byte[] body)
    {
        if (body.Length < 5)
        {
            return string.Empty;
        }

        var length = body[0] | (body[1] << 8) | (body[2] << 16) | (body[3] << 24);
        if (length < 0 || 4 + length > body.Length)
        {
            return string.Empty;
        }

        return Encoding.UTF8.GetString(body, 4, length);
    }

    public static int ResponseCode(byte[] body) =>
        body.Length < 4 ? 2 : body[0] | (body[1] << 8) | (body[2] << 16) | (body[3] << 24);

    public void WriteString(string value)
    {
        var raw = Encoding.UTF8.GetBytes(value);
        WriteUInt32((uint)raw.Length);
        _bytes.AddRange(raw);
        _bytes.Add(0);
    }

    public void WriteEmptyArray() => WriteUInt32(0);

    public byte[] ToArray() => _bytes.ToArray();

    private void WriteShortcuts(string id, string description, string trigger)
    {
        var entries = new List<(string Key, string Value)>();
        if (description.Length > 0)
        {
            entries.Add(("description", description));
        }

        if (trigger.Length > 0)
        {
            entries.Add(("preferred_trigger", trigger));
        }

        var lengthAt = ReserveLength();
        var start = _bytes.Count;
        Align(8);
        WriteString(id);
        WriteDictionary(entries);
        Patch(lengthAt, _bytes.Count - start);
    }

    private void WriteDictionary(List<(string Key, string Value)> entries)
    {
        var lengthAt = ReserveLength();
        var start = _bytes.Count;
        foreach (var (key, value) in entries)
        {
            Align(8);
            WriteString(key);
            WriteSignature("s");
            WriteString(value);
        }

        Patch(lengthAt, _bytes.Count - start);
    }

    private void WriteSignature(string value)
    {
        var raw = Encoding.ASCII.GetBytes(value);
        _bytes.Add((byte)raw.Length);
        _bytes.AddRange(raw);
        _bytes.Add(0);
    }

    private void WriteUInt32(uint value)
    {
        Align(4);
        _bytes.Add((byte)value);
        _bytes.Add((byte)(value >> 8));
        _bytes.Add((byte)(value >> 16));
        _bytes.Add((byte)(value >> 24));
    }

    private int ReserveLength()
    {
        Align(4);
        var at = _bytes.Count;
        _bytes.Add(0);
        _bytes.Add(0);
        _bytes.Add(0);
        _bytes.Add(0);
        return at;
    }

    private void Patch(int at, int length)
    {
        _bytes[at] = (byte)length;
        _bytes[at + 1] = (byte)(length >> 8);
        _bytes[at + 2] = (byte)(length >> 16);
        _bytes[at + 3] = (byte)(length >> 24);
    }

    private void Field(byte code, string signature, string value)
    {
        Align(8);
        _bytes.Add(code);
        WriteSignature(signature);
        if (signature == "g")
        {
            WriteSignature(value);
            return;
        }

        WriteString(value);
    }

    private void Align(int size)
    {
        while (_bytes.Count % size != 0)
        {
            _bytes.Add(0);
        }
    }
}
