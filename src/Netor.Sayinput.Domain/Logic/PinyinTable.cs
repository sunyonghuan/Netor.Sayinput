using System.Buffers.Binary;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 内置汉字读音表：把单字映射为 KWS 需要的「声母 + 带调韵母」。
/// 数据来自嵌入资源 <c>kws/pinyin-table.bin</c>，由 <c>scripts/new-pinyin-table.py</c> 从
/// pypinyin 离线导出，运行时不依赖任何第三方拼音库、不读文件系统、不做词库消歧。
/// 只读、线程安全、首次使用时加载一次。
/// </summary>
/// <remarks>
/// 表格式见 <c>docs/语音唤醒/策划/01-唤醒词关键词生成规范.md</c> §10.3，契约见 04 §2.2.1 WAKE-C7。
/// 加载失败不抛给调用方：所有查询按「无读音」处理，失败原因留在 <see cref="LoadError"/> 供上层记一次告警。
/// </remarks>
public static class PinyinTable
{
    /// <summary>嵌入资源名，与 csproj 的 LogicalName 一致。</summary>
    public const string ResourceName = "Netor.Sayinput.Domain.kws.pinyin-table.bin";

    /// <summary>表格式版本，与生成脚本一致。</summary>
    public const int FormatVersion = 1;

    private static readonly Lazy<Table?> LazyTable = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    private static string? _loadError;

    /// <summary>加载失败的描述；正常时为 null。上层应在首次查询后检查并记一次告警。</summary>
    public static string? LoadError => LazyTable.IsValueCreated ? _loadError : null;

    /// <summary>表是否可用。首次访问会触发加载。</summary>
    public static bool IsAvailable => LazyTable.Value is not null;

    /// <summary>
    /// 取单字读音。<paramref name="initial"/> 可能为空串（零声母，如「安」「儿」）。
    /// 字符不在覆盖码位内、表内无读音或表不可用时返回 false，不抛异常。
    /// </summary>
    public static bool TryGetSyllable(char ch, out string initial, out string final)
    {
        initial = string.Empty;
        final = string.Empty;

        var table = LazyTable.Value;
        if (table is null)
        {
            return false;
        }

        var index = ch - table.FirstCodePoint;
        if (index < 0 || index >= table.CharMap.Length)
        {
            return false;
        }

        var syllable = table.CharMap[index];
        if (syllable == Table.NoSyllable)
        {
            return false;
        }

        initial = table.Initials[syllable];
        final = table.Finals[syllable];
        return true;
    }

    /// <summary>
    /// 把一个词逐字转成音素序列。任一字符无读音即整词失败（不部分输出）。
    /// </summary>
    public static bool TryGetPhonemes(ReadOnlySpan<char> word, List<string> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (word.IsEmpty)
        {
            return false;
        }

        var start = destination.Count;
        foreach (var ch in word)
        {
            if (!TryGetSyllable(ch, out var initial, out var final))
            {
                destination.RemoveRange(start, destination.Count - start);
                return false;
            }

            if (initial.Length > 0)
            {
                destination.Add(initial);
            }

            destination.Add(final);
        }

        return true;
    }

    private static Table? Load()
    {
        _loadError = null;
        try
        {
            using var stream = typeof(PinyinTable).Assembly.GetManifestResourceStream(ResourceName);
            if (stream is null)
            {
                _loadError = $"找不到嵌入资源 {ResourceName}";
                return null;
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return Parse(buffer.ToArray());
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or BadImageFormatException)
        {
            _loadError = $"读音表加载失败：{ex.Message}";
            return null;
        }
    }

    private static Table Parse(byte[] data)
    {
        const int HeaderSize = 20;
        if (data.Length < HeaderSize)
        {
            throw new InvalidDataException($"长度 {data.Length} 小于头部 {HeaderSize}");
        }

        if (!data.AsSpan(0, 4).SequenceEqual("SPT1"u8))
        {
            throw new InvalidDataException("magic 不匹配，期望 SPT1");
        }

        var version = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
        if (version != FormatVersion)
        {
            throw new InvalidDataException($"版本 {version} 不受支持，期望 {FormatVersion}");
        }

        var initialCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6));
        var finalCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
        var syllableCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10));
        var firstCodePoint = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12));
        var charCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16));

        if (syllableCount == 0 || syllableCount >= Table.NoSyllable)
        {
            throw new InvalidDataException($"音节数 {syllableCount} 越界");
        }

        if (charCount == 0)
        {
            throw new InvalidDataException("字符数不能为 0");
        }

        var position = HeaderSize;
        var initials = ReadStrings(data, ref position, initialCount, "initial");
        var finals = ReadStrings(data, ref position, finalCount, "final");

        var syllableInitials = new string[syllableCount];
        var syllableFinals = new string[syllableCount];
        for (var i = 0; i < syllableCount; i++)
        {
            var initialIndex = ReadByte(data, ref position, "syllable initial");
            var finalIndex = ReadByte(data, ref position, "syllable final");
            if (initialIndex >= initialCount || finalIndex >= finalCount)
            {
                throw new InvalidDataException($"音节 {i} 的下标越界");
            }

            syllableInitials[i] = initials[initialIndex];
            syllableFinals[i] = finals[finalIndex];
        }

        var mapBytes = charCount * sizeof(ushort);
        if (data.Length - position != mapBytes)
        {
            throw new InvalidDataException(
                $"字符映射长度不符：剩余 {data.Length - position} 字节，期望 {mapBytes}");
        }

        var charMap = new ushort[charCount];
        for (var i = 0; i < charCount; i++)
        {
            var value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + (i * sizeof(ushort))));
            if (value != Table.NoSyllable && value >= syllableCount)
            {
                throw new InvalidDataException($"码位偏移 {i} 的音节下标 {value} 越界");
            }

            charMap[i] = value;
        }

        return new Table(firstCodePoint, syllableInitials, syllableFinals, charMap);
    }

    private static string[] ReadStrings(byte[] data, ref int position, int count, string label)
    {
        var result = new string[count];
        for (var i = 0; i < count; i++)
        {
            var length = ReadByte(data, ref position, label);
            if (data.Length - position < length)
            {
                throw new InvalidDataException($"{label} {i} 的字节数越过文件尾");
            }

            result[i] = System.Text.Encoding.UTF8.GetString(data, position, length);
            position += length;
        }

        return result;
    }

    private static byte ReadByte(byte[] data, ref int position, string label)
    {
        if (position >= data.Length)
        {
            throw new InvalidDataException($"{label} 读取越过文件尾");
        }

        return data[position++];
    }

    private sealed class Table
    {
        /// <summary>无读音标记。</summary>
        public const ushort NoSyllable = 0xFFFF;

        public Table(int firstCodePoint, string[] initials, string[] finals, ushort[] charMap)
        {
            FirstCodePoint = firstCodePoint;
            Initials = initials;
            Finals = finals;
            CharMap = charMap;
        }

        public int FirstCodePoint { get; }

        /// <summary>按音节下标索引的声母，空串表示零声母。</summary>
        public string[] Initials { get; }

        /// <summary>按音节下标索引的带调韵母。</summary>
        public string[] Finals { get; }

        /// <summary>按码位偏移索引的音节下标。</summary>
        public ushort[] CharMap { get; }
    }
}
