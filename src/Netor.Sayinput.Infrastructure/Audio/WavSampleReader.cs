using System.Buffers.Binary;
using Netor.Sayinput.Infrastructure.Speech;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 把 16 位 PCM WAV 读成 float32。多声道按声道平均混为单声道，非 16 kHz 的采样率原样保留，
/// 由调用方决定是否重采样。<see cref="WavPcm.TryParse"/> 已经是唯一的 WAV 解析口径，这里不另写一份。
/// </summary>
public static class WavSampleReader
{
    /// <summary>读取失败返回 null 并给出原因，不抛异常。</summary>
    public static float[]? TryRead(string path, out int sampleRate, out string? error)
    {
        sampleRate = 0;
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "未指定 WAV 路径。";
            return null;
        }

        if (!File.Exists(path))
        {
            error = "WAV 文件不存在：" + path;
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "读取 WAV 失败：" + ex.Message;
            return null;
        }

        if (!WavPcm.TryParse(bytes, out var parsed))
        {
            error = "只接受 16 位 PCM WAV（8–96 kHz，1–2 声道）。";
            return null;
        }

        sampleRate = parsed.SampleRate;
        var frames = parsed.DataLength / (parsed.Channels * 2);
        var samples = new float[frames];
        var data = bytes.AsSpan(parsed.DataOffset, parsed.DataLength);
        for (var i = 0; i < frames; i++)
        {
            if (parsed.Channels == 1)
            {
                samples[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(i * 2)..]) / 32768f;
                continue;
            }

            var left = BinaryPrimitives.ReadInt16LittleEndian(data[(i * 4)..]);
            var right = BinaryPrimitives.ReadInt16LittleEndian(data[((i * 4) + 2)..]);
            samples[i] = ((left + right) / 2f) / 32768f;
        }

        return samples;
    }
}
