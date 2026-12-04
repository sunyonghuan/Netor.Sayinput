using System.Text;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>a{sv} 里的一个条目：键、变体签名与实际值。</summary>
internal readonly record struct DBusVariant(string Key, string Signature, object? Value);

/// <summary>
/// 读 D-Bus 消息体。会话总线上的门户一律小端，这里按小端解析。
/// 对齐基准是消息体起点：调用方传入的是 <c>DBusSignal.Body</c>，
/// 消息体在消息头之后已按 8 字节对齐，因此相对 body 起点对齐与对端算法一致。
/// 只实现读门户结果需要的类型；遇到未知类型直接抛错，不猜。
/// </summary>
internal sealed class DBusReader
{
    private readonly byte[] _body;
    private readonly bool _little;
    private int _offset;

    public DBusReader(byte[] body, bool little = true)
    {
        _body = body ?? throw new ArgumentNullException(nameof(body));
        _little = little;
    }

    public int Position => _offset;

    public bool AtEnd => _offset >= _body.Length;

    public int ReadInt32() => unchecked((int)ReadUInt32());

    public uint ReadUInt32()
    {
        Align(4);
        return ReadUInt32Raw();
    }

    /// <summary>字符串：4 字节长度 + UTF-8 + 结尾 NUL。</summary>
    public string ReadString()
    {
        Align(4);
        var length = checked((int)ReadUInt32Raw());
        return ReadText(length);
    }

    /// <summary>签名：1 字节长度 + ASCII + NUL，不做对齐以外的填充。</summary>
    public string ReadSignature()
    {
        var length = ReadByte();
        var text = ReadText(length, Encoding.ASCII);
        return text;
    }

    /// <summary>读 <c>a{sv}</c>。门户的 Response 结果与选项回读都走这里。</summary>
    public IReadOnlyList<DBusVariant> ReadVariants()
    {
        var items = new List<DBusVariant>();
        var length = checked((int)ReadUInt32());
        Align(8);
        var end = _offset + length;
        while (_offset < end)
        {
            Align(8);
            var key = ReadString();
            var signature = ReadSignature();
            items.Add(new DBusVariant(key, signature, ReadValue(signature)));
        }

        return items;
    }
    /// <summary>按签名读一个值。数组返回 <see cref="object"/>[]，结构体返回同形数组。</summary>
    public object? ReadValue(string signature)
    {
        if (signature.Length == 0)
        {
            return null;
        }

        return signature[0] switch
        {
            'y' => ReadByte(),
            'b' => ReadUInt32() != 0,
            'n' => unchecked((short)(ushort)ReadRawAligned(2)),
            'q' => (ushort)ReadRawAligned(2),
            'i' => ReadInt32(),
            'u' => ReadUInt32(),
            'x' => unchecked((long)ReadRawAligned(8)),
            't' => ReadRawAligned(8),
            's' or 'o' => ReadString(),
            'g' => ReadSignature(),
            'v' => ReadValue(ReadSignature()),
            'a' => ReadArray(signature[1..]),
            '(' => ReadStruct(signature[1..^1]),
            _ => throw new NotSupportedException("不支持的 D-Bus 签名：" + signature),
        };
    }

    private object?[] ReadArray(string element)
    {
        var length = checked((int)ReadUInt32());
        Align(AlignmentOf(element[0]));
        var end = _offset + length;
        var items = new List<object?>();
        while (_offset < end)
        {
            items.Add(ReadValue(element));
        }

        return items.ToArray();
    }

    private object?[] ReadStruct(string members)
    {
        Align(8);
        return DBusSignatures.Split(members).Select(ReadValue).ToArray();
    }

    /// <summary>基础类型的对齐要求（D-Bus 规范：按类型起点对齐）。</summary>
    private static int AlignmentOf(char code) => code switch
    {
        'y' or 'g' or 'v' => 1,
        'n' or 'q' => 2,
        'b' or 'i' or 'u' or 's' or 'o' or 'a' => 4,
        'x' or 't' or 'd' or '(' or '{' => 8,
        _ => throw new NotSupportedException("不支持的 D-Bus 对齐类型：" + code),
    };

    private void Align(int size)
    {
        while (_offset % size != 0)
        {
            _offset++;
        }

        Ensure(0);
    }

    private byte ReadByte()
    {
        Ensure(1);
        return _body[_offset++];
    }

    private ulong ReadRawAligned(int size)
    {
        Align(size);
        Ensure(size);
        ulong value = 0;
        for (var i = 0; i < size; i++)
        {
            var shift = _little ? i * 8 : (size - 1 - i) * 8;
            value |= (ulong)_body[_offset + i] << shift;
        }

        _offset += size;
        return value;
    }

    private uint ReadUInt32Raw()
    {
        Ensure(4);
        var value = _little
            ? (uint)(_body[_offset] | (_body[_offset + 1] << 8) | (_body[_offset + 2] << 16) | (_body[_offset + 3] << 24))
            : (uint)((_body[_offset] << 24) | (_body[_offset + 1] << 16) | (_body[_offset + 2] << 8) | _body[_offset + 3]);
        _offset += 4;
        return value;
    }

    private string ReadText(int length, Encoding? encoding = null)
    {
        Ensure(length + 1);
        var text = (encoding ?? Encoding.UTF8).GetString(_body, _offset, length);
        _offset += length;
        if (_body[_offset] != 0)
        {
            throw new InvalidDataException("D-Bus 字符串缺少结尾 NUL（长度 " + length + "）。");
        }

        _offset++;
        return text;
    }

    private void Ensure(int count)
    {
        if (_offset + count > _body.Length)
        {
            throw new InvalidDataException("D-Bus 消息体提前结束。");
        }
    }
}
