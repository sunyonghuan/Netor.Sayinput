using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 短句补静音。回归背景：0.3–0.5 秒的语音送进进程内引擎会得到空结果，
/// 上层把它当成引擎故障报到面板（「转写引擎出错：转写结果为空。」）。
/// <para>
/// 实测结论和直觉相反：真正起作用的是<strong>开头那段静音</strong>，不是总时长。
/// 同一段 0.3 秒语音，只把总长补到 1.2 秒仍然空结果；
/// 前置 20 毫秒静音、总长只有 0.32 秒反而能出字。这里的用例锁住这个边界。
/// </para>
/// </summary>
[TestClass]
public sealed class SpeechPaddingTests
{
    private const int Rate = 16000;

    [TestMethod]
    public void 短音频前补静音做锚点()
    {
        // 补头部是这条修复的核心：以前只补尾部，实测无效。
        var samples = Ramp((int)(Rate * 0.3));

        var padded = SpeechPadding.PadForTranscription(samples, Rate);

        var head = (int)(Rate * SpeechPadding.HeadSilenceSeconds);
        CollectionAssert.AreEqual(new float[head], padded.Span[..head].ToArray(), "开头必须是静音锚点");
        CollectionAssert.AreEqual(samples, padded.Span[head..(head + samples.Length)].ToArray(), "原样本紧跟锚点");
    }

    [TestMethod]
    public void 短音频尾部也留静音()
    {
        // 语音贴着终点结束同样会空结果，尾部不能省。
        var samples = Ramp((int)(Rate * 0.3));

        var padded = SpeechPadding.PadForTranscription(samples, Rate);

        Assert.IsTrue(padded.Length >= samples.Length + (Rate * SpeechPadding.TailSilenceSeconds));
        Assert.AreEqual(0f, padded.Span[^1]);
    }

    [TestMethod]
    public void 补后总长不低于下限()
    {
        var padded = SpeechPadding.PadForTranscription(Ramp(64), Rate);

        Assert.IsTrue(padded.Length >= (int)(Rate * SpeechPadding.MinTranscribeSeconds));
    }

    [TestMethod]
    public void 够长的音频原样返回不拷贝()
    {
        var samples = Ramp((int)(Rate * 2.0));

        var padded = SpeechPadding.PadForTranscription(samples, Rate);

        Assert.AreEqual(samples.Length, padded.Length);
    }

    [TestMethod]
    public void 空音频保持为空()
    {
        var padded = SpeechPadding.PadForTranscription(ReadOnlyMemory<float>.Empty, Rate);

        Assert.AreEqual(0, padded.Length);
    }

    [TestMethod]
    public void 采样率无效时不补()
    {
        var samples = Ramp(64);

        var padded = SpeechPadding.PadForTranscription(samples, 0);

        Assert.AreEqual(samples.Length, padded.Length);
    }

    private static float[] Ramp(int length)
    {
        var buffer = new float[length];
        for (var i = 0; i < length; i++)
        {
            buffer[i] = 0.1f;
        }

        return buffer;
    }
}
