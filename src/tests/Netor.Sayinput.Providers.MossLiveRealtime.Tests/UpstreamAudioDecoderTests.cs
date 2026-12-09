using System.Buffers.Binary;
using Netor.Sayinput.Providers.MossLiveRealtime;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

/// <summary>
/// UpstreamAudioDecoder（下行音频解码与重采样）的纯逻辑单元测试：
/// base64 解码成功/失败、48kHz→24kHz 均值抽取、奇数残余丢弃与空输入。
/// 不依赖音频设备与网络，可在单元测试层直接运行。
/// </summary>
[TestClass]
public sealed class UpstreamAudioDecoderTests
{
    /// <summary>按 S16LE 小端把样本序列写入 PCM 字节数组（每样本 2 字节）。</summary>
    private static byte[] ToPcm16(params short[] samples)
    {
        var pcm = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2), samples[i]);
        }

        return pcm;
    }

    /// <summary>用例 1：合法 base64 解码成功，返回 true 且解出原始字节。</summary>
    [TestMethod]
    public void TryDecodeBase64_ValidBase64_DecodesOriginalBytes()
    {
        var original = ToPcm16(100, 200, -100, -200);
        var base64 = Convert.ToBase64String(original);

        Assert.IsTrue(UpstreamAudioDecoder.TryDecodeBase64(base64, out var pcm));
        CollectionAssert.AreEqual(original, pcm);
    }

    /// <summary>用例 2：非法 base64 返回 false 且不抛异常，pcm 为空数组。</summary>
    [TestMethod]
    public void TryDecodeBase64_InvalidBase64_ReturnsFalseWithEmptyPcm()
    {
        // 含 base64 字母表之外的字符（'-'、'!'），必定解码失败。
        Assert.IsFalse(UpstreamAudioDecoder.TryDecodeBase64("not-base64!!", out var pcm));
        Assert.IsNotNull(pcm);
        Assert.AreEqual(0, pcm.Length);
    }

    /// <summary>用例 3：样本对均值抽取，(100,200)→150、(-100,-200)→-150，输出仍为 S16LE。</summary>
    [TestMethod]
    public void Downsample48To24_AveragesSamplePairs()
    {
        var pcm48 = ToPcm16(100, 200, -100, -200);

        var pcm24 = UpstreamAudioDecoder.Downsample48To24(pcm48);

        // 两组输入 → 两个输出样本 = 4 字节。
        Assert.AreEqual(4, pcm24.Length);
        Assert.AreEqual((short)150, BinaryPrimitives.ReadInt16LittleEndian(pcm24.AsSpan(0, 2)));
        Assert.AreEqual((short)-150, BinaryPrimitives.ReadInt16LittleEndian(pcm24.AsSpan(2, 2)));
    }

    /// <summary>用例 4：输入 6 字节（一组 4 字节 + 残余 2 字节），残余被丢弃，输出 2 字节只含首组均值。</summary>
    [TestMethod]
    public void Downsample48To24_TrailingRemainder_Discarded()
    {
        // 首组 (100,200)，末尾残余一个不完整样本 999。
        var pcm48 = ToPcm16(100, 200, 999);
        Assert.AreEqual(6, pcm48.Length);

        var pcm24 = UpstreamAudioDecoder.Downsample48To24(pcm48);

        Assert.AreEqual(2, pcm24.Length);
        Assert.AreEqual((short)150, BinaryPrimitives.ReadInt16LittleEndian(pcm24));
    }

    /// <summary>用例 5：空输入返回空数组。</summary>
    [TestMethod]
    public void Downsample48To24_EmptyInput_ReturnsEmpty()
    {
        var pcm24 = UpstreamAudioDecoder.Downsample48To24(ReadOnlySpan<byte>.Empty);

        Assert.IsNotNull(pcm24);
        Assert.AreEqual(0, pcm24.Length);
    }
}