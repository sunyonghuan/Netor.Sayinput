using System.Text.Json;

namespace Netor.Sayinput.Providers.QianwenAsr.Tests;

/// <summary>
/// serve 模式的帧层与状态机黑盒验证（03 §3–§6）。全部用例用不可达地址或无效配置，
/// 不发起真实转写调用。
/// </summary>
[TestClass]
public sealed class QianwenSessionTests
{
    private const byte SessionStart = 0x01;
    private const byte AudioChunk = 0x02;
    private const byte SessionEnd = 0x03;
    private const byte Ping = 0x05;

    private const byte ProcessState = 0x80;
    private const byte Ready = 0x81;
    private const byte Failed = 0x84;
    private const byte Closed = 0x85;
    private const byte Pong = 0x86;

    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task 启动即上报就绪状态()
    {
        using var file = ConfigFile.Write();

        await using var probe = ProbeHarness.Start(file.FilePath);
        var payload = await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        Assert.IsNotNull(payload, "子进程启动后必须先发 ProcessState");
        using var document = JsonDocument.Parse(payload!);
        Assert.AreEqual("ready", document.RootElement.GetProperty("state").GetString());
    }

    [TestMethod]
    public async Task 缺少配置文件时上报unavailable并拒绝会话()
    {
        await using var probe = ProbeHarness.Start(configPath: null);

        var state = await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);
        Assert.IsNotNull(state);
        using (var document = JsonDocument.Parse(state!))
        {
            Assert.AreEqual("unavailable", document.RootElement.GetProperty("state").GetString());
        }

        await probe.SendJsonAsync(SessionStart, ProbeHarness.SessionStart()).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(Failed, ShortWait).ConfigureAwait(false);
        Assert.IsNotNull(failed, "配置不可用时必须回 Failed");
        using var failedDocument = JsonDocument.Parse(failed!);
        Assert.AreEqual(1009, failedDocument.RootElement.GetProperty("code").GetInt32());

        var closed = await probe.ReadUntilAsync(Closed, ShortWait).ConfigureAwait(false);
        Assert.IsNotNull(closed);
        using var closedDocument = JsonDocument.Parse(closed!);
        Assert.AreEqual("failed", closedDocument.RootElement.GetProperty("reason").GetString());
    }

    [TestMethod]
    public async Task Ping帧回Pong()
    {
        using var file = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        await probe.SendFrameAsync(Ping, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);

        var pong = await probe.ReadUntilAsync(Pong, ShortWait).ConfigureAwait(false);
        Assert.IsNotNull(pong, "Ping 必须回 Pong");
        Assert.AreEqual(0, pong!.Length);
    }

    [TestMethod]
    public async Task 音频格式不符被拒绝且不建连()
    {
        using var file = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        // 48 kHz 与主进程固定上送的 16 kHz 不一致：必须在建连前就拒绝（03 §5.2）。
        await probe.SendJsonAsync(SessionStart, ProbeHarness.SessionStart(sampleRate: 48000))
            .ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(Failed, ShortWait).ConfigureAwait(false);
        Assert.IsNotNull(failed);
        using var document = JsonDocument.Parse(failed!);
        Assert.AreEqual(1006, document.RootElement.GetProperty("code").GetInt32());
    }

    [TestMethod]
    public async Task 协议版本不符被拒绝()
    {
        using var file = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        await probe.SendJsonAsync(SessionStart, ProbeHarness.SessionStart(protocolVersion: 1)).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(Failed, ShortWait).ConfigureAwait(false);
        Assert.IsNotNull(failed);
        using var document = JsonDocument.Parse(failed!);
        Assert.AreEqual(1005, document.RootElement.GetProperty("code").GetInt32());
    }

    [TestMethod]
    public async Task 无活动会话时音频帧被丢弃且不产出帧()
    {
        using var file = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        await probe.SendFrameAsync(AudioChunk, new byte[1280]).ConfigureAwait(false);

        // 无会话时不产任何下行帧：等 1 s 应超时。
        await Assert.ThrowsExactlyAsync<TimeoutException>(async () =>
            await probe.ReadFrameAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false)).ConfigureAwait(false);
    }

    [TestMethod]
    public async Task 连续未知帧超限判协议错并退出()
    {
        using var file = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        // 上限 100 帧（03 §3 规则 2）：发 101 帧未知上行帧后通道必须终止。
        for (var i = 0; i < 101; i++)
        {
            await probe.SendFrameAsync(0x10, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
        }

        Assert.IsTrue(
            await WaitForExitAsync(probe).ConfigureAwait(false),
            "连续未知帧超限后子进程应自行退出");
    }

    [TestMethod]
    public async Task 不可达地址回连接失败并收尾()
    {
        // 127.0.0.1:9 是 discard 端口，必然连不上，不会产生真实调用。
        using var file = ConfigFile.Write(endpoint: "wss://127.0.0.1:9/inference");
        await using var probe = ProbeHarness.Start(file.FilePath);
        await probe.ReadUntilAsync(ProcessState, ShortWait).ConfigureAwait(false);

        await probe.SendJsonAsync(SessionStart, ProbeHarness.SessionStart()).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(Failed, TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        Assert.IsNotNull(failed, "连不上时必须回 Failed");

        using (var document = JsonDocument.Parse(failed!))
        {
            var code = document.RootElement.GetProperty("code").GetInt32();

            // 1001 连接失败 / 1004 握手超时：两者都表示「服务不可达」。
            Assert.IsTrue(code is 1001 or 1004, "连接类失败应为 1001 或 1004，实际 " + code);
        }

        var closed = await probe.ReadUntilAsync(Closed, ShortWait).ConfigureAwait(false);
        Assert.IsNotNull(closed, "建连失败后必须写 Closed(failed)");
    }

    private static async Task<bool> WaitForExitAsync(ProbeHarness probe)
    {
        // 子进程退出时 stdout 关闭，ReadFrameAsync 返回 null。
        var deadline = DateTime.UtcNow + ShortWait;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var frame = await probe.ReadFrameAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
                if (frame is null)
                {
                    return true;
                }
            }
            catch (TimeoutException)
            {
                continue;
            }
        }

        return false;
    }
}
