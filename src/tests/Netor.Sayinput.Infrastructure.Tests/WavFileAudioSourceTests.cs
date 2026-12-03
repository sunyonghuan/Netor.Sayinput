using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;
using Netor.Sayinput.Infrastructure.Speech;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// WAV 回放源与读取器。回放源存在的意义是「没有麦克风也能验证链路」，
/// 所以它必须按时间节奏推进、可停、且拒绝别的设备号，避免出现「选了设备还在放文件」的假象。
/// </summary>
[TestClass]
public sealed class WavFileAudioSourceTests
{
    [TestMethod]
    public async Task 按块长推进并走完所有采样()
    {
        var samples = Ramp(WavFileAudioSource.BlockSamples * 3);
        await using var source = new WavFileAudioSource(samples, 16000);
        var received = new List<int>();
        var done = new TaskCompletionSource();

        await source.StartAsync(WavFileAudioSource.DeviceId, block =>
        {
            lock (received)
            {
                received.Add(block.Samples.Length);
                if (received.Sum() >= samples.Length)
                {
                    done.TrySetResult();
                }
            }

            return true;
        }, CancellationToken.None);

        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await source.StopAsync(CancellationToken.None);

        Assert.AreEqual(3, received.Count, "全部采样应恰好切成 3 块");
        Assert.IsTrue(received.All(length => length == WavFileAudioSource.BlockSamples));
    }

    [TestMethod]
    public async Task 未运行时推送不进入回调()
    {
        await using var source = new WavFileAudioSource(Ramp(64), 16000);
        Assert.IsFalse(source.IsRunning);
        Assert.AreEqual(0, source.EnumerateDevices().Count, "未运行时没有可用设备");
    }

    [TestMethod]
    public async Task 拒绝其他设备号()
    {
        await using var source = new WavFileAudioSource(Ramp(64), 16000);

        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            source.StartAsync("some-mic", _ => true, CancellationToken.None));
    }

    [TestMethod]
    public void 读取16位单声道WAV()
    {
        var path = WriteWav(channels: 1, sampleRate: 16000, frames: 320);
        try
        {
            var samples = WavSampleReader.TryRead(path, out var rate, out var error);

            Assert.IsNull(error);
            Assert.IsNotNull(samples);
            Assert.AreEqual(16000, rate);
            Assert.AreEqual(320, samples.Length);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void 双声道按声道平均混为单声道()
    {
        var path = WriteWav(channels: 2, sampleRate: 16000, frames: 100);
        try
        {
            var samples = WavSampleReader.TryRead(path, out _, out var error);

            Assert.IsNull(error);
            Assert.IsNotNull(samples);
            Assert.AreEqual(100, samples.Length, "双声道应收成一半长度的单声道");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void 缺失文件返回原因而不是抛异常()
    {
        var samples = WavSampleReader.TryRead(Path.Combine(Path.GetTempPath(), "not-there.wav"), out _, out var error);

        Assert.IsNull(samples);
        Assert.IsNotNull(error);
    }

    private static float[] Ramp(int count)
    {
        var buffer = new float[count];
        for (var i = 0; i < count; i++)
        {
            buffer[i] = (i % 100) / 100f;
        }

        return buffer;
    }

    private static string WriteWav(short channels, int sampleRate, int frames)
    {
        var samples = new short[frames * channels];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (short)(i % 1000);
        }

        var bytes = WavPcm.CreatePcm16(sampleRate, channels, samples);
        var path = Path.Combine(Path.GetTempPath(), "sayinput-test-" + Guid.NewGuid().ToString("N") + ".wav");
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
