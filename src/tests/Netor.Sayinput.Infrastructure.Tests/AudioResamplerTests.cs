using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 流式重采样的关键约束：分块与整段必须得到同样多的输出点，且块边界不能出现台阶。
/// 旧实现每块从位置 0 重算，并把块末点原地补成插值结果，导致点数偏多、边界有台阶。
/// </summary>
[TestClass]
public sealed class AudioResamplerTests
{
    private const int SourceRate = 48000;
    private const int TargetRate = 16000;

    /// <summary>持续 1 秒的正弦波，48 kHz。</summary>
    private static float[] Sine(int sampleRate, double seconds, double frequency = 440)
    {
        var count = (int)(sampleRate * seconds);
        var samples = new float[count];
        for (var i = 0; i < count; i++)
        {
            samples[i] = (float)Math.Sin(2 * Math.PI * frequency * i / sampleRate);
        }

        return samples;
    }

    [TestMethod]
    public void 分块与整段输出点数一致()
    {
        var source = Sine(SourceRate, 1.0);

        var whole = new List<float>();
        var oneShot = new AudioResampler(SourceRate, TargetRate);
        oneShot.Append(whole, source);
        oneShot.Flush(whole);

        // 模拟 WASAPI：每个包 20 ms。
        var packet = SourceRate / 50;
        var chunked = new List<float>();
        var streaming = new AudioResampler(SourceRate, TargetRate);
        for (var offset = 0; offset < source.Length; offset += packet)
        {
            var length = Math.Min(packet, source.Length - offset);
            streaming.Append(chunked, source.AsSpan(offset, length));
        }

        streaming.Flush(chunked);

        Assert.AreEqual(whole.Count, chunked.Count, "整段与分块应产出同样多的采样点");
        Assert.AreEqual(TargetRate, whole.Count, "1 秒 48 kHz 应得到 16000 点");
    }

    [TestMethod]
    public void 分块结果与整段结果逐点一致()
    {
        var source = Sine(SourceRate, 0.5);

        var whole = new List<float>();
        var oneShot = new AudioResampler(SourceRate, TargetRate);
        oneShot.Append(whole, source);
        oneShot.Flush(whole);

        var packet = SourceRate / 50;
        var chunked = new List<float>();
        var streaming = new AudioResampler(SourceRate, TargetRate);
        for (var offset = 0; offset < source.Length; offset += packet)
        {
            streaming.Append(chunked, source.AsSpan(offset, Math.Min(packet, source.Length - offset)));
        }

        streaming.Flush(chunked);

        Assert.AreEqual(whole.Count, chunked.Count);
        for (var i = 0; i < whole.Count; i++)
        {
            Assert.AreEqual(whole[i], chunked[i], 1e-6f, "第 " + i + " 点与整段结果不一致");
        }
    }

    /// <summary>
    /// 块边界不应出现台阶：相邻输出点的差值不得超过正弦波在该采样率下应有的最大斜率。
    /// 旧实现在每 320 点处把「原地保持」写进结果，差值会明显跳大。
    /// </summary>
    [TestMethod]
    public void 块边界没有台阶()
    {
        const double frequency = 440;
        var source = Sine(SourceRate, 1.0, frequency);

        var packet = SourceRate / 50;
        var output = new List<float>();
        var streaming = new AudioResampler(SourceRate, TargetRate);
        for (var offset = 0; offset < source.Length; offset += packet)
        {
            streaming.Append(output, source.AsSpan(offset, Math.Min(packet, source.Length - offset)));
        }

        streaming.Flush(output);

        // 理想正弦在 16 kHz 下的相邻点最大差值 ≈ 2π f / fs。
        var limit = 2 * Math.PI * frequency / TargetRate * 1.05;

        // 每个包边界对应 320 个输出点，只在边界附近检查，避免把正弦峰值处的正常斜率算成台阶。
        var boundary = SourceRate / 50 * TargetRate / SourceRate;
        for (var index = 1; index < output.Count; index++)
        {
            var isNearBoundary = index % boundary is 0 or 1;
            if (!isNearBoundary)
            {
                continue;
            }

            var delta = Math.Abs(output[index] - output[index - 1]);
            Assert.IsTrue(
                delta <= limit,
                "边界附近第 " + index + " 点跳变 " + delta.ToString("0.000") + " 超过上限 " + limit.ToString("0.000"));
        }
    }

    [TestMethod]
    public void 相同采样率直通()
    {
        var source = Sine(16000, 0.1);
        var output = new List<float>();
        var resampler = new AudioResampler(16000, 16000);

        resampler.Append(output, source);
        resampler.Flush(output);

        Assert.IsTrue(resampler.IsPassthrough);
        Assert.AreEqual(source.Length, output.Count);
        CollectionAssert.AreEqual(source, output);
    }

    [TestMethod]
    public void 空块不产出也不改变状态()
    {
        var source = Sine(SourceRate, 0.2);
        var output = new List<float>();
        var resampler = new AudioResampler(SourceRate, TargetRate);

        resampler.Append(output, ReadOnlySpan<float>.Empty);
        Assert.AreEqual(0, output.Count);

        resampler.Append(output, source);
        resampler.Flush(output);
        Assert.AreEqual(3200, output.Count, "0.2 秒应得到 3200 点");
    }

    [TestMethod]
    public void 复位后重新开始()
    {
        var resampler = new AudioResampler(SourceRate, TargetRate);
        var first = new List<float>();
        resampler.Append(first, Sine(SourceRate, 0.1));
        resampler.Flush(first);

        resampler.Reset();

        var second = new List<float>();
        resampler.Append(second, Sine(SourceRate, 0.1));
        resampler.Flush(second);

        Assert.AreEqual(first.Count, second.Count, "复位后应与首次输出点数相同");
    }
}
