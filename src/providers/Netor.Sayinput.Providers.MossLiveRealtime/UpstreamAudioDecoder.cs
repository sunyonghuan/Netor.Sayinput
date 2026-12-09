using System.Buffers.Binary;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// MOSS 下行音频解码与重采样（纯逻辑、无 IO、BCL-only、Native AOT 兼容）：
/// 上游以 base64 携带 S16LE 小端 48kHz PCM，这里解码后按整数 2:1 均值抽取
/// 降为 24kHz S16LE，供本地播放链路使用。
/// </summary>
public static class UpstreamAudioDecoder
{
    /// <summary>
    /// 尝试把 base64 文本解码为 PCM 字节。失败（非法 base64）返回 false 且不抛异常，
    /// 此时 <paramref name="pcm"/> 为空数组。
    /// </summary>
    /// <param name="base64">MOSS 下行事件中的 base64 音频负载。</param>
    /// <param name="pcm">解码得到的 PCM 字节；失败时为空数组。</param>
    /// <returns>解码成功返回 true，否则 false。</returns>
    public static bool TryDecodeBase64(string base64, out byte[] pcm)
    {
        // 按 base64 长度上界（每 4 字符最多 3 字节）预分配，避免二次分配。
        var buffer = new byte[base64.Length / 4 * 3 + 3];
        if (Convert.TryFromBase64String(base64, buffer, out var written))
        {
            pcm = written == buffer.Length ? buffer : buffer.AsSpan(0, written).ToArray();
            return true;
        }

        pcm = Array.Empty<byte>();
        return false;
    }

    /// <summary>
    /// 48kHz → 24kHz 整数 2:1 均值抽取：输入 S16LE 小端 PCM，
    /// 每相邻两个样本求平均（(a+b)/2，整数除法向零截断），输出 24kHz S16LE。
    /// 输出字节数为有效输入的一半；输入字节数不是 4 的倍数时，
    /// 忽略末尾不足一组（4 字节）的残余；空输入返回空数组。
    /// </summary>
    /// <param name="pcm48">48kHz S16LE 小端 PCM 字节。</param>
    /// <returns>24kHz S16LE 小端 PCM 字节。</returns>
    public static byte[] Downsample48To24(ReadOnlySpan<byte> pcm48)
    {
        // 一组 = 两个 16 位样本 = 4 字节；不足一组的末尾残余直接丢弃。
        var groupCount = pcm48.Length / 4;
        if (groupCount == 0)
        {
            return Array.Empty<byte>();
        }

        var pcm24 = new byte[groupCount * 2];
        for (var i = 0; i < groupCount; i++)
        {
            var a = BinaryPrimitives.ReadInt16LittleEndian(pcm48.Slice(i * 4, 2));
            var b = BinaryPrimitives.ReadInt16LittleEndian(pcm48.Slice(i * 4 + 2, 2));
            var avg = (short)((a + b) / 2);
            BinaryPrimitives.WriteInt16LittleEndian(pcm24.AsSpan(i * 2, 2), avg);
        }

        return pcm24;
    }
}