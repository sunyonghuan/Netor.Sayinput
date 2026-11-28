using System.Buffers.Binary;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>把 16kHz 单声道 float32 收成 PCM16 WAV，供 HTTP input_audio 使用。</summary>
internal static class Pcm16Wav
{
    public static byte[] Encode(ReadOnlyMemory<float> samples, int sampleRate)
    {
        if (sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        }

        var count = samples.Length;
        var dataBytes = checked(count * 2);
        var buffer = new byte[44 + dataBytes];
        WriteAscii(buffer, 0, "RIFF");
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4), 36 + dataBytes);
        WriteAscii(buffer, 8, "WAVE");
        WriteAscii(buffer, 12, "fmt ");
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(28), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(34), 16);
        WriteAscii(buffer, 36, "data");
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(40), dataBytes);

        var source = samples.Span;
        var pcm = buffer.AsSpan(44);
        for (var i = 0; i < count; i++)
        {
            var clamped = Math.Clamp(source[i], -1f, 1f);
            BinaryPrimitives.WriteInt16LittleEndian(pcm[(i * 2)..], (short)Math.Round(clamped * 32767f));
        }

        return buffer;
    }

    private static void WriteAscii(byte[] buffer, int offset, string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            buffer[offset + i] = (byte)text[i];
        }
    }
}
