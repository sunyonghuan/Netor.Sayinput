using System.Buffers.Binary;

namespace Netor.Sayinput.Infrastructure.Speech;

internal readonly record struct ParsedWav(int SampleRate, short Channels, short BitsPerSample, int DataOffset, int DataLength);

/// <summary>只接受 16 位 PCM WAV。坏文件返回 false，不抛异常。</summary>
internal static class WavPcm
{
    public const int MaxBytes = 8 * 1024 * 1024;

    public static byte[] CreatePcm16(int sampleRate, short channels, ReadOnlySpan<short> samples)
    {
        var dataBytes = samples.Length * sizeof(short);
        var buffer = new byte[44 + dataBytes];
        "RIFF"u8.CopyTo(buffer);
        WriteInt(buffer, 4, 36 + dataBytes);
        "WAVE"u8.CopyTo(buffer.AsSpan(8));
        "fmt "u8.CopyTo(buffer.AsSpan(12));
        WriteInt(buffer, 16, 16);
        WriteShort(buffer, 20, 1);
        WriteShort(buffer, 22, channels);
        WriteInt(buffer, 24, sampleRate);
        var blockAlign = channels * 2;
        WriteInt(buffer, 28, sampleRate * blockAlign);
        WriteShort(buffer, 32, (short)blockAlign);
        WriteShort(buffer, 34, 16);
        "data"u8.CopyTo(buffer.AsSpan(36));
        WriteInt(buffer, 40, dataBytes);
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples).CopyTo(buffer.AsSpan(44));
        return buffer;
    }

    public static bool TryParse(ReadOnlySpan<byte> wav, out ParsedWav parsed)
    {
        parsed = default;
        if (wav.Length < 44 || wav.Length > MaxBytes)
            return false;
        if (!wav.StartsWith("RIFF"u8) || !wav.Slice(8, 4).SequenceEqual("WAVE"u8))
            return false;

        short format = 0;
        short channels = 0;
        short bits = 0;
        var rate = 0;
        var dataOffset = -1;
        var dataLength = 0;
        var offset = 12;
        while (offset + 8 <= wav.Length)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(wav.Slice(offset + 4));
            if (size < 0 || offset > wav.Length - 8 - size)
                return false;

            var id = wav.Slice(offset, 4);
            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                format = BinaryPrimitives.ReadInt16LittleEndian(wav.Slice(offset + 8));
                channels = BinaryPrimitives.ReadInt16LittleEndian(wav.Slice(offset + 10));
                rate = BinaryPrimitives.ReadInt32LittleEndian(wav.Slice(offset + 12));
                bits = BinaryPrimitives.ReadInt16LittleEndian(wav.Slice(offset + 22));
            }
            else if (id.SequenceEqual("data"u8))
            {
                dataOffset = offset + 8;
                dataLength = size;
                break;
            }

            offset += 8 + size + (size & 1);
        }

        if (format != 1 || channels is < 1 or > 2 || bits != 16 || rate < 8_000 || rate > 96_000)
            return false;
        if (dataOffset < 0 || dataLength <= 0 || dataLength % (channels * 2) != 0)
            return false;

        parsed = new ParsedWav(rate, channels, bits, dataOffset, dataLength);
        return true;
    }

    private static void WriteInt(byte[] buffer, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset), value);

    private static void WriteShort(byte[] buffer, int offset, short value) =>
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(offset), value);
}
