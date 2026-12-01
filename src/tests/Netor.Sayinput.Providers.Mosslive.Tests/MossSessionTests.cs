using System.Text.Json;

namespace Netor.Sayinput.Providers.Mosslive.Tests;

/// <summary>
/// <c>MossSession</c> 的帧层与状态机（03 §4–§7）。覆盖不依赖上游可达的路径：
/// 就绪握手、Ping/Pong、参数拒绝、配置不可用、重复会话、未知帧、断流退出。
/// </summary>
[TestClass]
public sealed class MossSessionTests
{
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task 启动即发ProcessState_ready()
    {
        using var config = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(config.FilePath);

        var payload = await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(payload, "进程启动后必须先发 ProcessState（03 §5.1）");

        using var document = JsonDocument.Parse(payload);
        Assert.AreEqual("ready", document.RootElement.GetProperty("state").GetString());
    }

    [TestMethod]
    public async Task Ping回Pong()
    {
        using var config = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(config.FilePath);

        Assert.IsNotNull(await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false), "应先收到 ProcessState");

        await probe.SendFrameAsync(0x05, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);

        var pong = await probe.ReadUntilAsync(0x86, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(pong, "Ping 必须回 Pong（03 §5.9）");
        Assert.AreEqual(0, pong.Length, "Pong 载荷为空");
    }

    [TestMethod]
    public async Task 缺配置文件时报告unavailable且不回落到ready()
    {
        await using var probe = ProbeHarness.Start(configPath: null);

        var payload = await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(payload, "配置缺失时仍需发 ProcessState");

        using var document = JsonDocument.Parse(payload);
        Assert.AreEqual("unavailable", document.RootElement.GetProperty("state").GetString());
        Assert.AreEqual("缺少 --config 参数", document.RootElement.GetProperty("message").GetString());
    }

    [TestMethod]
    public async Task 缺apiKey时报告unavailable且原因不含配置值()
    {
        using var config = ConfigFile.Write(apiKey: null);
        await using var probe = ProbeHarness.Start(config.FilePath);

        var payload = await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(payload);

        using var document = JsonDocument.Parse(payload);
        Assert.AreEqual("unavailable", document.RootElement.GetProperty("state").GetString());
        Assert.AreEqual("缺少 API Key，请在设置页填写后重试", document.RootElement.GetProperty("message").GetString());
    }

    [TestMethod]
    public async Task 配置文件不是合法JSON时报告unavailable()
    {
        using var config = ConfigFile.WriteRaw("{ not json ");
        await using var probe = ProbeHarness.Start(config.FilePath);

        var payload = await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(payload);

        using var document = JsonDocument.Parse(payload);
        Assert.AreEqual("unavailable", document.RootElement.GetProperty("state").GetString());
        Assert.AreEqual("配置文件不是合法 JSON", document.RootElement.GetProperty("message").GetString());
    }

    [TestMethod]
    public async Task 地址不是ws协议时报告unavailable()
    {
        using var config = ConfigFile.Write(endpoint: "https://api.example.com/v1/realtime");
        await using var probe = ProbeHarness.Start(config.FilePath);

        var payload = await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(payload);

        using var document = JsonDocument.Parse(payload);
        Assert.AreEqual("unavailable", document.RootElement.GetProperty("state").GetString());
        StringAssert.Contains(document.RootElement.GetProperty("message").GetString()!, "wss://");
    }

    [TestMethod]
    public async Task 协议版本不匹配回Failed1005与Closed()
    {
        using var config = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(config.FilePath);
        Assert.IsNotNull(await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false));

        await probe.SendJsonAsync(0x01, ProbeHarness.SessionStart(protocolVersion: 1)).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(0x84, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(failed, "版本不匹配必须回 Failed（03 §5.2）");

        using (var document = JsonDocument.Parse(failed))
        {
            Assert.AreEqual(1005, document.RootElement.GetProperty("code").GetInt32());
            Assert.IsFalse(document.RootElement.GetProperty("recoverable").GetBoolean());
        }

        var closed = await probe.ReadUntilAsync(0x85, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(closed, "Failed 之后必须 Closed");
        using var closedDocument = JsonDocument.Parse(closed);
        Assert.AreEqual("failed", closedDocument.RootElement.GetProperty("reason").GetString());
    }

    [TestMethod]
    public async Task 音频格式不支持回Failed1006()
    {
        using var config = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(config.FilePath);
        Assert.IsNotNull(await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false));

        // 主进程恒定上送 16 kHz，这里故意声明 8 kHz 验证子进程会拒绝（03 §5.2）。
        await probe.SendJsonAsync(0x01, ProbeHarness.SessionStart(sampleRate: 8000)).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(0x84, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(failed);

        using var document = JsonDocument.Parse(failed);
        Assert.AreEqual(1006, document.RootElement.GetProperty("code").GetInt32());
    }

    [TestMethod]
    public async Task 配置不可用时开会话回Failed1009()
    {
        using var config = ConfigFile.Write(apiKey: null);
        await using var probe = ProbeHarness.Start(config.FilePath);

        var state = await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(state);

        await probe.SendJsonAsync(0x01, ProbeHarness.SessionStart()).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(0x84, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(failed);

        using var document = JsonDocument.Parse(failed);
        Assert.AreEqual(1009, document.RootElement.GetProperty("code").GetInt32());
    }

    [TestMethod]
    public async Task 建连失败回Failed1001且通道可继续使用()
    {
        // 127.0.0.1:9 是保留的丢弃端口，连接会立即被拒。
        using var config = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(config.FilePath);
        Assert.IsNotNull(await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false));

        await probe.SendJsonAsync(0x01, ProbeHarness.SessionStart()).ConfigureAwait(false);

        var failed = await probe.ReadUntilAsync(0x84, FrameTimeout).ConfigureAwait(false);
        Assert.IsNotNull(failed, "不可达地址应回 Failed");

        int code;
        using (var document = JsonDocument.Parse(failed))
        {
            code = document.RootElement.GetProperty("code").GetInt32();
            Assert.AreEqual(1001, code, "连接被拒属 provider.connectFailed");
            Assert.IsTrue(document.RootElement.GetProperty("recoverable").GetBoolean(), "1001 可恢复");
        }

        Assert.IsNotNull(await probe.ReadUntilAsync(0x85, FrameTimeout).ConfigureAwait(false), "Failed 后必须 Closed");

        // 通道未终止：Ping 仍应答，说明还能接下一次会话（03 §5.7）。
        await probe.SendFrameAsync(0x05, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
        Assert.IsNotNull(await probe.ReadUntilAsync(0x86, FrameTimeout).ConfigureAwait(false), "失败后通道仍须可用");
    }

    [TestMethod]
    public async Task 未知帧被跳过后仍正常应答Ping()
    {
        using var config = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(config.FilePath);
        Assert.IsNotNull(await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false));

        // 03 §3 规则 2：未知类型跳过载荷继续，不中断通道。
        await probe.SendFrameAsync(0x7A, new byte[] { 1, 2, 3 }).ConfigureAwait(false);
        await probe.SendFrameAsync(0x05, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);

        Assert.IsNotNull(await probe.ReadUntilAsync(0x86, FrameTimeout).ConfigureAwait(false));
    }

    [TestMethod]
    public async Task 上行出现下行帧时判协议错误()
    {
        using var config = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(config.FilePath);
        Assert.IsNotNull(await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false));

        // 0x82 是下行 Partial，出现在上行通道属方向位错误（03 §3 规则 4）。
        await probe.SendFrameAsync(0x82, "{}"u8.ToArray()).ConfigureAwait(false);

        var stderr = await WaitForStderrAsync(probe, "方向").ConfigureAwait(false);
        Assert.IsTrue(stderr, "应记录方向位错误到 stderr");
    }

    [TestMethod]
    public async Task 主进程关闭stdin后子进程自行退出()
    {
        using var config = ConfigFile.Write();
        await using var probe = ProbeHarness.Start(config.FilePath);
        Assert.IsNotNull(await probe.ReadUntilAsync(0x80, FrameTimeout).ConfigureAwait(false));

        probe.CloseStdin();

        // 03 §2：主进程关闭 stdin 即表示不再有输入，子进程应完成收尾并退出。
        var exited = await WaitForExitAsync(probe).ConfigureAwait(false);
        Assert.IsTrue(exited, "关闭 stdin 后子进程必须退出");
    }

    private static async Task<bool> WaitForStderrAsync(ProbeHarness probe, string fragment)
    {
        var deadline = DateTime.UtcNow + FrameTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (probe.Stderr.Any(line => line.Contains(fragment, StringComparison.Ordinal)))
            {
                return true;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        return false;
    }

    private static async Task<bool> WaitForExitAsync(ProbeHarness probe)
    {
        var deadline = DateTime.UtcNow + FrameTimeout;
        while (DateTime.UtcNow < deadline)
        {
            // stdout 结束是子进程退出的可靠信号；读失败即视为已退出。
            var frame = await TryReadAsync(probe).ConfigureAwait(false);
            if (frame is null)
            {
                return true;
            }

            await Task.Delay(20).ConfigureAwait(false);
        }

        return false;
    }

    private static async Task<object?> TryReadAsync(ProbeHarness probe)
    {
        try
        {
            return await probe.ReadFrameAsync(TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return "still-running";
        }
    }
}
