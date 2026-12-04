using System.Globalization;
using System.Text;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

internal readonly record struct DBusSignal(string? Path, string? Interface, string? Member, byte[] Body);

/// <summary>
/// 按小端把会话门户要用的消息写成字节。对齐相对消息体起点，消息体本身按 8 字节对齐。
/// 数组长度只计元素字节，不含「长度字段之后到首元素」的对齐填充；元素之间因对齐产生的
/// 填充属于数组内容。这一点算错，对端读出的第一个元素就会错位。
/// </summary>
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
        var fieldBytes = fields.ToArray();
        header.WriteUInt32((uint)body.Length);
        header.WriteUInt32(serial);
        header.WriteUInt32((uint)fieldBytes.Length);
        header._bytes.AddRange(fieldBytes);
        header.Align(8);
        header._bytes.AddRange(body);
        return header.ToArray();
    }

    /// <summary>创建会话的参数：<c>a{sv}</c>，只给两个 token，其余交给门户默认值。</summary>
    public static byte[] CreateSessionOptions(string handleToken, string sessionToken)
    {
        var body = new DBusWriter();
        body.WriteOptions(
            ("handle_token", "s", handleToken),
            ("session_handle_token", "s", sessionToken));
        return body.ToArray();
    }

    /// <summary>SelectDevices：<c>o</c> 会话句柄 + <c>a{sv}</c> 选项（types 位掩码 1 = 键盘）。</summary>
    public static byte[] SelectDevices(string session, uint deviceTypes)
    {
        var body = new DBusWriter();
        body.WriteString(session);
        body.WriteOptions(("types", "u", deviceTypes));
        return body.ToArray();
    }

    /// <summary>Start：<c>o</c> 会话句柄 + 父窗口 <c>s</c> + <c>a{sv}</c> 选项。</summary>
    public static byte[] Start(string session, string parentWindow, string handleToken)
    {
        var body = new DBusWriter();
        body.WriteString(session);
        body.WriteString(parentWindow);
        body.WriteOptions(("handle_token", "s", handleToken));
        return body.ToArray();
    }

    /// <summary>NotifyKeyboardKeysym：<c>o</c> 会话句柄 + <c>a{sv}</c> 选项（按键状态与键码）。</summary>
    public static byte[] NotifyKeyboardKeysym(string session, bool pressed, uint keysym)
    {
        var body = new DBusWriter();
        body.WriteString(session);
        body.WriteOptions(
            ("keysym", "u", keysym),
            ("state", "u", pressed ? 1u : 0u));
        return body.ToArray();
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

    public void WriteInt32(int value) => WriteUInt32(unchecked((uint)value));

    /// <summary>
    /// 写 <c>a{sv}</c>：每个条目给出键、变体签名（<c>s</c> / <c>o</c> / <c>u</c> / <c>a{sv}</c>）与值。
    /// 门户方法的选项字典只用这几种值类型，不实现任意变体。
    /// </summary>
    public void WriteOptions(params (string Key, string Signature, object Value)[] entries)
    {
        var lengthAt = ReserveLength();
        Align(8);
        var start = _bytes.Count;
        WriteVariantEntries(entries);
        Patch(lengthAt, _bytes.Count - start);
    }

    /// <summary>空 <c>a{sv}</c>：零长度数组本身就是合法的空字典。</summary>
    public void WriteEmptyOptions() => WriteEmptyArray();

    public byte[] ToArray() => _bytes.ToArray();

    private void WriteVariantEntries((string Key, string Signature, object Value)[] entries)
    {
        for (var i = 0; i < entries.Length; i++)
        {
            if (i > 0)
            {
                Align(8);
            }

            var (key, signature, value) = entries[i];
            WriteString(key);
            WriteSignature(signature);
            WriteValue(signature, value);
        }
    }

    private void WriteValue(string signature, object value)
    {
        if (signature == "u")
        {
            WriteUInt32(Convert.ToUInt32(value, CultureInfo.InvariantCulture));
            return;
        }

        if (signature.StartsWith("a{sv}", StringComparison.Ordinal))
        {
            var nested = ((IEnumerable<(string Key, string Signature, object Value)>)value).ToArray();
            WriteOptions(nested);
            return;
        }

        WriteString(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
    }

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
        Align(8);
        var start = _bytes.Count;
        WriteString(id);
        WriteDictionary(entries);
        Patch(lengthAt, _bytes.Count - start);
    }

    private void WriteDictionary(List<(string Key, string Value)> entries)
    {
        var lengthAt = ReserveLength();
        Align(8);
        var start = _bytes.Count;
        for (var i = 0; i < entries.Count; i++)
        {
            if (i > 0)
            {
                Align(8);
            }

            var (key, value) = entries[i];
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
