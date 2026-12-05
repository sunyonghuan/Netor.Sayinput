using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.Mosslive.Tests;

/// <summary>
/// 真实上游端到端：用真实密钥与一段 16 kHz WAV 驱动完整会话，验证能取回正确文本。
/// **默认不跑**：需要环境变量 <c>SAYINPUT_MOSS_API_KEY</c>，且会消耗真实额度。
/// 未提供密钥或样本时 <see cref="Assert.Inconclusive(string)"/>，不伪造通过。
/// </summary>
[TestClass]
public sealed class MossLiveEndToEndTests
{
    private const int AudioChunkBytes = 1280;

    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(40);

    [TestMethod]
    public async Task 真实音频经子进程转写后返回终稿()
    {
        var apiKey = Environment.GetEnvironmentVariable("SAYINPUT_MOSS_API_KEY");
        var wavPath = Environment.GetEnvironmentVariable("SAYINPUT_MOSS_WAV");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Assert.Inconclusive("未设置 SAYINPUT_MOSS_API_KEY，跳过真实上游端到端用例");
            return;
        }

        if (string.IsNullOrWhiteSpace(wavPath) || !File.Exists(wavPath))
        {
            Assert.Inconclusive("未设置 SAYINPUT_MOSS_WAV（16 kHz 单声道 WAV），跳过端到端用例");
            return;
        }

        using var config = ConfigFile.Write(
            endpoint: "wss://api.mosi.cn/v1/realtime",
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

        // 计时基准与收集器共用，否则 Partial 到达时刻无法与推流结束对齐。
        var watch = System.Diagnostics.Stopwatch.StartNew();

        // 真实客户端始终并发读取：先发完再读会让服务端响应在管道里堆积。
        var collector = new FrameCollector(probe, watch);
        var reading = collector.RunAsync();

        var pcm = ReadWavPcm(wavPath);
        Assert.IsTrue(pcm.Length > 0, "样本音频不能为空");

        // 推送节奏决定结论的含义，必须可选：
        //   realtime = 按 40 ms 实时节奏（探针视角，验证上游会在音频未完时先给快照）
        //   fast     = 不限速一次灌完（**主进程真实行为**：VAD 切段后整段已录好，不存在边录边推）
        // L1 是否真的能「说完之前出字」完全取决于主进程能否边录边推，因此两种都要跑。
        var pace = Environment.GetEnvironmentVariable("SAYINPUT_E2E_PACE");
        var realtime = !string.Equals(pace, "fast", StringComparison.OrdinalIgnoreCase);

        // 按设定节奏推送。
        var sent = 0;

        for (var offset = 0; offset < pcm.Length; offset += AudioChunkBytes)
        {
            var size = Math.Min(AudioChunkBytes, pcm.Length - offset);
            await probe.SendFrameAsync(0x02, new ReadOnlyMemory<byte>(pcm, offset, size)).ConfigureAwait(false);
            sent++;

            if (realtime)
            {
                var wait = (sent * 40.0) - watch.Elapsed.TotalMilliseconds;
                if (wait > 0)
                {
                    await Task.Delay((int)wait).ConfigureAwait(false);
                }
            }
        }


        var pushEndedAt = watch.Elapsed;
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

        WriteDiagnostics(pcm.Length, pushEndedAt, collector);
        WriteAc1Verdict(pcm.Length, pushEndedAt, collector, realtime);

        Assert.IsNotNull(collector.Final, "必须收到 Final");

        // 子进程对每个上游 Done 都发一条 Final（长音频会被上游自己切成多轮），
        // 因此要看拼起来的全文，不能只看最后一条。
        var rejoined = string.Concat(collector.Finals.Select(f => f.Text));
        Assert.IsTrue(rejoined.Length > 0, "拼起来的终稿不能为空");

        // 段号必须严格递增，否则主进程的 partials 字典会覆盖错段。
        for (var i = 1; i < collector.Finals.Count; i++)
        {
            Assert.IsTrue(
                collector.Finals[i].SegmentId > collector.Finals[i - 1].SegmentId,
                $"Final 的 segmentId 必须递增，实际 {collector.Finals[i - 1].SegmentId} → {collector.Finals[i].SegmentId}");
        }
    }

    /// <summary>并发收集下行帧，直到 Closed 或流结束。</summary>
    private sealed class FrameCollector
    {
        private readonly ProbeHarness _probe;
        private readonly System.Diagnostics.Stopwatch _watch;

        public FrameCollector(ProbeHarness probe, System.Diagnostics.Stopwatch watch)
        {
            _probe = probe;
            _watch = watch;
        }

        public List<string> Partials { get; } = [];

        /// <summary>与 <see cref="Partials"/> 一一对应的到达时刻，用于判定首个草稿出现在推流结束前。</summary>
        public List<TimeSpan> PartialTimes { get; } = [];

        /// <summary>
        /// 全部终稿，按到达顺序。子进程对每个上游 <c>Done</c> 都发一条 <c>Final</c> 并递增 segmentId（
        /// 长音频会被上游自己切成多轮），因此不能只留最后一条：那样看不出到底是上游分轮还是真的丢了文本。
        /// </summary>
        public List<(int SegmentId, string Text, TimeSpan At)> Finals { get; } = [];

        /// <summary>最后一条终稿，保留供既有断言使用。</summary>
        public string? Final => Finals.Count == 0 ? null : Finals[^1].Text;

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
                        Partials.Add(ReadText(text));
                        PartialTimes.Add(_watch.Elapsed);
                        break;

                    case 0x83:
                        var (segmentId, finalText) = ReadFinal(text);
                        Finals.Add((segmentId, finalText, _watch.Elapsed));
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

        private static string ReadText(string payload)
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.GetProperty("text").GetString() ?? string.Empty;
        }

        /// <summary>读终稿帧的 segmentId 与 text；segmentId 缺失按 -1，便于定位帧格式偏差。</summary>
        private static (int SegmentId, string Text) ReadFinal(string payload)
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var segmentId = root.TryGetProperty("segmentId", out var id) && id.TryGetInt32(out var value) ? value : -1;
            return (segmentId, root.GetProperty("text").GetString() ?? string.Empty);
        }
    }

    /// <summary>
    /// 输出 Partial 时序诊断（不含密钥与用户数据，仅自造样本）。
    /// 用于判定 AC-1「首字早于松手」：首条 Partial 的到达时刻必须早于音频推完。
    /// 未设 <c>SAYINPUT_E2E_DIAG</c> 时只写控制台。
    /// </summary>
    private static void WriteDiagnostics(int pcmBytes, TimeSpan pushEndedAt, FrameCollector collector)
    {
        var lines = new List<string>
        {
            $"audioSeconds={pcmBytes / 32000.0:F2}",
            $"pushEndedAt={pushEndedAt.TotalMilliseconds:F0}ms",
            $"partialCount={collector.Partials.Count}",
        };

        for (var i = 0; i < collector.Partials.Count; i++)
        {
            lines.Add(
                $"partial[{i}] at={collector.PartialTimes[i].TotalMilliseconds:F0}ms "
                + $"len={collector.Partials[i].Length} text={collector.Partials[i]}");
        }

        lines.Add($"finalCount={collector.Finals.Count}");

        for (var i = 0; i < collector.Finals.Count; i++)
        {
            var (segmentId, finalText, at) = collector.Finals[i];
            lines.Add($"final[{i}] seg={segmentId} at={at.TotalMilliseconds:F0}ms text={finalText}");
        }

        lines.Add("rejoined=" + string.Concat(collector.Finals.Select(f => f.Text)));

        var text = string.Join(Environment.NewLine, lines);
        Console.WriteLine(text);

        var diagPath = Environment.GetEnvironmentVariable("SAYINPUT_E2E_DIAG");
        if (!string.IsNullOrWhiteSpace(diagPath))
        {
            File.WriteAllText(diagPath, text);
        }
    }

    /// <summary>
    /// 按推送节奏给 AC-1 结论。两种节奏下的含义完全不同，不能混读：
    /// <list type="bullet">
    /// <item>realtime：证明上游会在音频未完时先给快照（探针视角）。</item>
    /// <item>fast：主进程真实行为（VAD 切段后整段已录好）。此时若 Partial 仍晚于推流结束，
    /// 就说明推完才解码，L1 根本不可能「说完之前出字」。</item>
    /// </list>
    /// </summary>
    private static void WriteAc1Verdict(int pcmBytes, TimeSpan pushEndedAt, FrameCollector collector, bool realtime)
    {
        var pace = realtime ? "realtime" : "fast";
        var audioMs = pcmBytes / 32.0;

        if (collector.Partials.Count == 0)
        {
            Console.WriteLine($"[AC-1/{pace}] 无 Partial，无可判定（上游未给快照）");
            return;
        }

        var firstPartial = collector.PartialTimes[0];
        var beforePushEnd = firstPartial < pushEndedAt;
        var savedMs = (pushEndedAt - firstPartial).TotalMilliseconds;

        Console.WriteLine(
            $"[AC-1/{pace}] audio={audioMs:F0}ms pushEnded={pushEndedAt.TotalMilliseconds:F0}ms "
            + $"firstPartial={firstPartial.TotalMilliseconds:F0}ms 早于推完={beforePushEnd} 提前量={savedMs:F0}ms");

        if (!realtime && !beforePushEnd)
        {
            Console.WriteLine(
                "[AC-1/fast] 结论：主进程真实推送节奏下，首条快照晚于整段音频推完。"
                + "L1 只转发快照、不改变推流时机，因此本轮无法实现「说完之前出字」——"
                + "要真出字必须先做 L2（边录边推）。");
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
