using System.Text;

namespace Netor.Sayinput.Providers.Mosslive.Tests;

/// <summary>
/// 用真实上游会话验证追踪开关：开启后 stderr 确实出现上下行报文，且全程不出现 API Key。
/// <para>
/// <b>默认不跑</b>：需要 <c>SAYINPUT_MOSS_API_KEY</c> 与 <c>SAYINPUT_MOSS_WAV</c>，会消耗真实额度。
/// 未提供时 <see cref="Assert.Inconclusive(string)"/>，不伪造通过。
/// </para>
/// </summary>
[TestClass]
public sealed class UpstreamTraceEndToEndTests
{
    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(40);

    [TestMethod]
    public async Task 开启追踪后上下行报文入stderr且不泄密()
    {
        var apiKey = Environment.GetEnvironmentVariable("SAYINPUT_MOSS_API_KEY");
        var wavPath = Environment.GetEnvironmentVariable("SAYINPUT_MOSS_WAV");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Assert.Inconclusive("未设置 SAYINPUT_MOSS_API_KEY，跳过追踪端到端用例");
            return;
        }

        if (string.IsNullOrWhiteSpace(wavPath) || !File.Exists(wavPath))
        {
            Assert.Inconclusive("未设置 SAYINPUT_MOSS_WAV（16 kHz 单声道 WAV），跳过追踪端到端用例");
            return;
        }

        using var config = ConfigFile.Write(
            endpoint: "wss://api.mosi.cn/v1/realtime",
            apiKey: apiKey,
            model: "moss-live-1.0",
            trace: true);

        await using var probe = ProbeHarness.Start(config.FilePath);

        var state = await probe.ReadUntilAsync(0x80, SessionTimeout).ConfigureAwait(false);
        Assert.IsNotNull(state, "应收到 ProcessState");

        // 只发会话开始与结束：足以产生上行控制报文与下行事件，不必整段上传音频。
        await probe.SendJsonAsync(0x01, ProbeHarness.SessionStart()).ConfigureAwait(false);
        var ready = await probe.ReadUntilAsync(0x81, SessionTimeout).ConfigureAwait(false);
        Assert.IsNotNull(ready, "建连成功应回 Ready");

        await probe.SendFrameAsync(0x03, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);

        // 给追踪输出落地留时间，然后断言。
        await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);

        var stderr = string.Join('\n', probe.Stderr);

        Assert.IsTrue(
            stderr.Contains("mosslive ->", StringComparison.Ordinal),
            "开启 traceUpstream 后应出现上行报文行。实际 stderr：\n" + stderr);
        Assert.IsTrue(
            stderr.Contains("mosslive <-", StringComparison.Ordinal),
            "开启 traceUpstream 后应出现下行报文行。实际 stderr：\n" + stderr);
        Assert.IsFalse(
            stderr.Contains(apiKey, StringComparison.Ordinal),
            "追踪输出出现了 API Key，这是硬性禁止项");
    }

    [TestMethod]
    public async Task 未开追踪时没有报文行()
    {
        var apiKey = Environment.GetEnvironmentVariable("SAYINPUT_MOSS_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Assert.Inconclusive("未设置 SAYINPUT_MOSS_API_KEY，跳过追踪端到端用例");
            return;
        }

        using var config = ConfigFile.Write(
            endpoint: "wss://api.mosi.cn/v1/realtime",
            apiKey: apiKey,
            model: "moss-live-1.0");

        await using var probe = ProbeHarness.Start(config.FilePath);
        var state = await probe.ReadUntilAsync(0x80, SessionTimeout).ConfigureAwait(false);
        Assert.IsNotNull(state);

        await probe.SendJsonAsync(0x01, ProbeHarness.SessionStart()).ConfigureAwait(false);
        _ = await probe.ReadUntilAsync(0x81, SessionTimeout).ConfigureAwait(false);
        await probe.SendFrameAsync(0x03, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);

        var stderr = string.Join('\n', probe.Stderr);
        Assert.IsFalse(
            stderr.Contains("mosslive <-", StringComparison.Ordinal),
            "默认不应输出下行报文。实际 stderr：\n" + stderr);
    }
}
