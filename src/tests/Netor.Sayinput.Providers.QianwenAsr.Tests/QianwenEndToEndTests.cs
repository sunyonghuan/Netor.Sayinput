using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.QianwenAsr.Tests;

/// <summary>
/// 真实上游端到端：用真实密钥与一段 16 kHz WAV 驱动完整会话，验证能取回正确文本。
/// **默认不跑**：需要环境变量 <c>SAYINPUT_QWEN_API_KEY</c>，且会消耗真实额度。
/// 未提供密钥或样本时 <see cref="Assert.Inconclusive(string)"/>，不伪造通过。
/// </summary>
[TestClass]
public sealed class QianwenEndToEndTests
{
    private const int AudioChunkBytes = 1280;

    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(60);

    [TestMethod]
    public async Task 真实音频经子进程转写后返回终稿()
    {
        var apiKey = Environment.GetEnvironmentVariable("SAYINPUT_QWEN_API_KEY");
        var wavPath = Environment.GetEnvironmentVariable("SAYINPUT_QWEN_WAV");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Assert.Inconclusive("未设置 SAYINPUT_QWEN_API_KEY，跳过真实上游端到端用例");
            return;
        }

        if (string.IsNullOrWhiteSpace(wavPath) || !File.Exists(wavPath))
        {
            Assert.Inconclusive("未设置 SAYINPUT_QWEN_WAV（16 kHz 单声道 WAV），跳过端到端用例");
            return;
        }

        using var config = ConfigFile.Write(
            endpoint: "wss://maas.qianwenaiapi.com/api-ws/v1/inference",
            apiKey: apiKey,
            drainTimeoutMs: 3000);

        await using var probe = ProbeHarness.Start(config.FilePath);

        var state = await probe.ReadUntilAsync(0x80, SessionTimeout).ConfigureAwait(false);
        Assert.IsNotNull(state, "应收到 ProcessState");

        using (var document = JsonDocument.Parse(state))
        {
            Assert.AreEqual("ready", document.RootElement.GetProperty("state").GetString());
        }

        await probe.SendJsonAsync(0x01, ProbeHarness.SessionStart()).ConfigureAwait(false);

        var ready = await probe.ReadUntilAsync(0x81, SessionTimeout).ConfigureAwait(false);
        Assert.IsNotNull(ready, "建连成功应回 Ready（03 §5.4）");

        // 真实客户端始终并发读取：先发完再读会让服务端响应在管道里堆积。
        var collector = new FrameCollector(probe);
        var reading = collector.RunAsync();

        var pcm = ReadWavPcm(wavPath);
        Assert.IsTrue(pcm.Length > 0, "样本音频不能为空");

        // 按 40 ms 实时节奏推送：服务端要求实时速度上送。
        var sent = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();

        for (var offset = 0; offset < pcm.Length; offset += AudioChunkBytes)
        {
            var size = Math.Min(AudioChunkBytes, pcm.Length - offset);
            await probe.SendFrameAsync(0x02, new ReadOnlyMemory<byte>(pcm, offset, size)).ConfigureAwait(false);
            sent++;

            var wait = (sent * 40.0) - watch.Elapsed.TotalMilliseconds;
            if (wait > 0)
            {
                await Task.Delay((int)wait).ConfigureAwait(false);
            }
        }

        await probe.SendFrameAsync(0x03, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);

        var finished = await Task.WhenAny(reading, Task.Delay(SessionTimeout)).ConfigureAwait(false);
        Assert.AreSame(reading, finished, "会话未在超时内结束");

        var closed = collector.ClosedJson;
        Assert.IsNotNull(closed, "应收到 Closed");

        using (var document = JsonDocument.Parse(closed))
        {
            var root = document.RootElement;
            Assert.AreEqual("completed", root.GetProperty("reason").GetString());
            Assert.AreEqual(sent, root.GetProperty("audioChunks").GetInt32(), "上行帧数必须等于已发送帧数");
        }

        Assert.IsTrue(collector.Finals.Count > 0, "必须收到至少一条 Final（03 §5.6：一句一次）");
        Assert.IsTrue(
            collector.Finals.Any(text => text.Length > 0),
            "Final 文本不能全为空");

        // Partial 数量由上游决定（可能只给终稿），因此只记录不强制；
        // 但若收到过 Partial，同一句的终稿不得短于该句最后一条快照。
        foreach (var (segmentId, snapshot) in collector.LastSnapshotBySegment)
        {
            var final = collector.FinalsBySegment.TryGetValue(segmentId, out var value) ? value : null;
            if (final is null)
            {
                continue;
            }

            Assert.IsTrue(
                final.Length >= snapshot.Length,
                $"句 {segmentId} 的终稿必须覆盖该句最后一条快照");
        }

        // 打印实测轨迹：句边界、快照覆盖与耗时是校准 maxSentenceSilence 的唯一依据。
        Console.WriteLine($"[实测] 上行帧数 {sent}，总耗时 {watch.Elapsed.TotalSeconds:F2}s");
        Console.WriteLine($"[实测] Partial {collector.Partials.Count} 条：{string.Join(" | ", collector.Partials)}");
        Console.WriteLine($"[实测] Final {collector.Finals.Count} 条：{string.Join(" | ", collector.Finals)}");

        foreach (var (segmentId, snapshot) in collector.LastSnapshotBySegment.OrderBy(pair => pair.Key))
        {
            var final = collector.FinalsBySegment.TryGetValue(segmentId, out var value) ? value : "<无终稿>";
            Console.WriteLine($"[实测] 句 {segmentId}：快照「{snapshot}」→ 终稿「{final}」");
        }
    }

    /// <summary>并发收集下行帧，直到 Closed 或流结束。</summary>
    private sealed class FrameCollector
    {
        private readonly ProbeHarness _probe;

        public FrameCollector(ProbeHarness probe) => _probe = probe;

        public List<string> Partials { get; } = [];

        public List<string> Finals { get; } = [];

        public Dictionary<int, string> LastSnapshotBySegment { get; } = [];

        public Dictionary<int, string> FinalsBySegment { get; } = [];

        public string? ClosedJson { get; private set; }

        public async Task RunAsync()
        {
            var deadline = DateTime.UtcNow + SessionTimeout;

            while (DateTime.UtcNow < deadline)
            {
                (byte Type, byte[] Payload)? frame;
                try
                {
                    frame = await _probe.ReadFrameAsync(deadline - DateTime.UtcNow).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    return;
                }

                if (frame is null)
                {
                    return;
                }

                var text = Encoding.UTF8.GetString(frame.Value.Payload);

                switch (frame.Value.Type)
                {
                    case 0x82:
                        var (partialSegment, partialText) = ReadSegmentText(text);
                        Partials.Add(partialText);
                        LastSnapshotBySegment[partialSegment] = partialText;
                        break;

                    case 0x83:
                        var (finalSegment, finalText) = ReadSegmentText(text);
                        Finals.Add(finalText);
                        FinalsBySegment[finalSegment] = finalText;
                        break;

                    case 0x84:
                        Assert.Fail("上游报失败：" + text);
                        break;

                    case 0x85:
                        ClosedJson = text;
                        return;
                }
            }
        }

        private static (int SegmentId, string Text) ReadSegmentText(string payload)
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var segmentId = root.TryGetProperty("segmentId", out var segment) ? segment.GetInt32() : 0;
            var text = root.TryGetProperty("text", out var value) ? value.GetString() ?? string.Empty : string.Empty;
            return (segmentId, text);
        }
    }

    /// <summary>取标准 WAV 的 PCM 数据段；样本格式不符时直接断言失败。</summary>
    private static byte[] ReadWavPcm(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var sampleRate = BitConverter.ToInt32(bytes, 24);
        var channels = BitConverter.ToInt16(bytes, 22);
        var bits = BitConverter.ToInt16(bytes, 34);

        Assert.AreEqual(16000, sampleRate, "样本必须是 16 kHz");
        Assert.AreEqual(1, (int)channels, "样本必须是单声道");
        Assert.AreEqual(16, (int)bits, "样本必须是 16 位");

        return bytes[44..];
    }
}
