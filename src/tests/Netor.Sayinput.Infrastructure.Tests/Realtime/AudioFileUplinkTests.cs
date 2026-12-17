using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Domain.Realtime;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests.Realtime;

/// <summary>
/// 音频文件模拟麦克风的端到端用例（9c 批次 B15）：把 <c>.tmp/e2e/sample-zh.wav</c>
/// 按 20 ms 块经宿主送入真实 Provider 子进程，再上送本地假上游，验证整条上行链路。不连外网。
/// <para>前置条件：已构建 <c>Netor.Sayinput.Providers.QwenRealtime</c>（Debug / net10.0）。</para>
/// </summary>
[TestClass]
public sealed class AudioFileUplinkTests
{
    private const string SessionId = "0123456789abcdef0123456789abcdef";
    private const int BlockSamples = 320;

    /// <summary>Provider 子进程上行合块所含 640 B 帧数：3200 B / 640 B = 5，即 100 ms 音频一块。</summary>
    private const int UplinkChunkFrames = 5;
    private const int SampleRate = 16000;
    private const int MaxRootSearchLevels = 6;
    private const string RelativeWavPath = ".tmp/e2e/sample-zh.wav";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 用 WAV 文件模拟麦克风采集回调：320 样本（20 ms）一块推入宿主，
    /// 假上游收到的 input_audio_buffer.append 数量应大致等于 floor(总帧数 / 5)（上行按 100 ms 合块）。
    /// </summary>
    [TestMethod]
    public async Task WavFile_经上行泵与宿主送达假上游()
    {
        string wavPath = FindSampleWav();
        float[] samples = ReadWavAsFloats(wavPath);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = cts.Token;
        FakeRealtimeProviderFixture? fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            var host = CreateHost(fixture);
            await using var _ = host;
            await host.StartAsync(CreateOptions(fixture), ct).ConfigureAwait(false);
            await HandshakeAsync(fixture, ct).ConfigureAwait(false);

            // 后台收集：假上游循环收消息，统计 input_audio_buffer.append 条数。
            var counting = CancellationTokenSource.CreateLinkedTokenSource(ct);
            counting.CancelAfter(TimeSpan.FromSeconds(20));
            Task<int> collector = CollectAppendCountAsync(fixture.Upstream, counting.Token);

            // 模拟真实采集回调节奏：每 20 ms 推一块（320 样本 @ 16 kHz）。
            // 连续突发推入会在宿主的有界队列（容量 100）里丢帧，那是背压设计而非链路缺陷；
            // 模拟麦克风必须按设备节奏喂入，才反映真实运行时的上行情况。
            int total = samples.Length / BlockSamples;
            for (var i = 0; i < total; i++)
            {
                var block = new float[BlockSamples];
                Array.Copy(samples, i * BlockSamples, block, 0, BlockSamples);
                host.PushInput(block, SampleRate);
                await Task.Delay(20, ct).ConfigureAwait(false);
            }

            // Provider 子进程上行按 100 ms 合块（3200 B = 5 × 640 B 帧）再整块上送，
            // 故 append 条数为帧数的 1/5：floor(total / 5) 个满块；末尾不满 3200 B 的残余不补发。
            // 容差 ±2：覆盖收集器 20 s 超时窗口的边界抖动与可能的残余块。
            int expected = total / UplinkChunkFrames;
            int received = await collector.ConfigureAwait(false);

            Console.WriteLine($"[WavUplink] frames={total} expectedChunks={expected} received={received} droppedInput={host.DroppedInputCount}");
            Assert.IsTrue(received >= 1, "假上游应至少收到 1 条 input_audio_buffer.append");
            Assert.IsTrue(
                Math.Abs(received - expected) <= 2,
                $"append 数量应大致等于 {expected}（帧数 {total} 的 1/5，±2），实际 {received}");
        }
        finally
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>从 <see cref="AppContext.BaseDirectory"/> 向上最多 6 级查找存在样本的仓库根。</summary>
    private static string FindSampleWav()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i <= MaxRootSearchLevels && dir is not null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, RelativeWavPath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        Assert.Inconclusive($"缺少 {RelativeWavPath}");
        return string.Empty;
    }

    /// <summary>
    /// 校验 RIFF/WAVE 头并把 PCM16 小端转为 float（除以 32768f）。
    /// 头部按 RIFF chunk 遍历定位 fmt 与 data，不假定固定 44 字节。
    /// </summary>
    private static float[] ReadWavAsFloats(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12
            || !MatchAscii(bytes, 0, "RIFF")
            || !MatchAscii(bytes, 8, "WAVE"))
        {
            Assert.Inconclusive($"{path} 不是 RIFF/WAVE 文件");
        }

        int fmtIndex = FindChunk(bytes, 12, "fmt ");
        int dataIndex = FindChunk(bytes, 12, "data");
        if (fmtIndex < 0 || dataIndex < 0)
        {
            Assert.Inconclusive($"{path} 缺少 fmt 或 data 块");
        }

        ushort audioFormat = BitConverter.ToUInt16(bytes, fmtIndex + 8);
        ushort channels = BitConverter.ToUInt16(bytes, fmtIndex + 10);
        uint sampleRate = BitConverter.ToUInt32(bytes, fmtIndex + 12);
        ushort bitsPerSample = BitConverter.ToUInt16(bytes, fmtIndex + 22);
        if (audioFormat != 1)
        {
            Assert.Inconclusive($"{path} audioFormat={audioFormat}，仅支持 PCM(1)");
        }

        if (channels != 1 || sampleRate != SampleRate || bitsPerSample != 16)
        {
            Assert.Inconclusive(
                $"{path} 需为单声道 / 16000 Hz / 16 bit，实际 {channels} 声道 / {sampleRate} Hz / {bitsPerSample} bit");
        }

        int dataOffset = dataIndex + 8;
        uint dataBytes = BitConverter.ToUInt32(bytes, dataIndex + 4);
        int available = Math.Min((int)dataBytes, bytes.Length - dataOffset);
        int sampleCount = Math.Max(0, available / 2);
        var result = new float[sampleCount];
        for (var i = 0; i < sampleCount; i++)
        {
            result[i] = BitConverter.ToInt16(bytes, dataOffset + (i * 2)) / 32768f;
        }

        return result;
    }

    /// <summary>定位指定 id 的 chunk，返回其在文件中的偏移；找不到返回 -1。</summary>
    private static int FindChunk(byte[] bytes, int start, string id)
    {
        int offset = start;
        while (offset + 8 <= bytes.Length)
        {
            if (MatchAscii(bytes, offset, id))
            {
                return offset;
            }

            uint size = BitConverter.ToUInt32(bytes, offset + 4);
            offset += 8 + (int)size + (int)(size % 2);
        }

        return -1;
    }

    private static bool MatchAscii(byte[] bytes, int offset, string text)
    {
        if (offset < 0 || offset + text.Length > bytes.Length)
        {
            return false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (bytes[offset + i] != (byte)text[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>循环接收假上游消息直到超时，统计含 input_audio_buffer.append 的条数。</summary>
    private static async Task<int> CollectAppendCountAsync(FakeUpstreamServer upstream, CancellationToken ct)
    {
        var count = 0;
        try
        {
            while (true)
            {
                string text = await upstream.ReceiveTextAsync(ct).ConfigureAwait(false);
                if (text.Contains("input_audio_buffer.append", StringComparison.Ordinal))
                {
                    count++;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 超时或取消：返回已统计的数量。
        }

        return count;
    }

    /// <summary>经工厂建立宿主，并强制转为具体类型以访问 internal 计数属性。</summary>
    private static RealtimeProviderProcessHost CreateHost(FakeRealtimeProviderFixture fixture)
    {
        return (RealtimeProviderProcessHost)new RealtimeProviderProcessHost.Factory(fixture.Registry, fixture.ConfigStore)
            .Create(SessionId, fixture.ProviderId);
    }

    /// <summary>与用例一致的会话启动参数。</summary>
    private static RealtimeSessionOptions CreateOptions(FakeRealtimeProviderFixture fixture)
    {
        return new RealtimeSessionOptions(
            fixture.ProviderId,
            "qwen-realtime-test",
            "Cherry",
            [],
            TimeSpan.FromSeconds(6));
    }

    /// <summary>
    /// 与假上游完成握手：Provider 发 session.update，假上游回 session.created / session.updated。
    /// 照 RealtimeSessionUpstreamTests.HandshakeAsync 的应答 JSON。
    /// </summary>
    private static async Task HandshakeAsync(FakeRealtimeProviderFixture fixture, CancellationToken ct)
    {
        FakeUpstreamServer upstream = fixture.Upstream;

        await upstream.AcceptAsync(ct).ConfigureAwait(false);
        await upstream.SendTextAsync(
            "{\"type\":\"session.created\",\"session\":{\"id\":\"up-sess-1\"}}",
            ct).ConfigureAwait(false);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(StepTimeout);
        string update = await upstream.ReceiveTextAsync(deadline.Token).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(update);
        Assert.AreEqual(
            "session.update",
            doc.RootElement.GetProperty("type").GetString(),
            "握手期间假上游应先收到 session.update");
        await upstream.SendTextAsync("{\"type\":\"session.updated\",\"session\":{}}", ct).ConfigureAwait(false);
    }
}
