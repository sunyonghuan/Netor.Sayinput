using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

/// <summary>
/// moss-live-realtime serve 帧层黑盒测试·生命周期分册（05 §3–§4）：
/// 协议版本不匹配 Failed→Closed 后可重开、SessionClose 丢弃计数、
/// stdin EOF 正常退出、未知帧跳过不中断。
/// 与主文件 RealtimeSessionFrameTests.cs 为同一 partial 类，
/// 直接复用其 private 夹具 ServeProbe 与载荷辅助（partial 各部分共享成员访问域）。
/// </summary>
public sealed partial class RealtimeSessionFrameTests
{
    /// <summary>上行 InputAudio（05 §4，AudioHeader + PCM）。</summary>
    private const byte FrameInputAudio = 0x11;

    /// <summary>上行 SessionClose（05 §4）。</summary>
    private const byte FrameSessionClose = 0x15;

    /// <summary>下行 Failed（05 §4，错误码 + recoverable）。</summary>
    private const byte FrameFailed = 0x97;

    /// <summary>下行 Closed（05 §4，reason + 会话计数）。</summary>
    private const byte FrameClosed = 0x98;

    /// <summary>协议未定义的未知帧类型（05 §3：接收方应跳过不中断）。</summary>
    private const byte FrameUnknown = 0x7F;

    /// <summary>
    /// protocolVersion=2 的 SessionOpen 应被拒：先收 0x97 Failed
    /// （code=2005、recoverable=false），再收 0x98 Closed（reason=failed）；
    /// 进程不退出，随后发合法 open 仍能收到 0x91 Ready（05 §3–§4）。
    /// </summary>
    [TestMethod]
    public async Task SessionOpen_WrongVersion_ReturnsFailed2005ThenClosed()
    {
        using var probe = new ServeProbe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // 读掉启动的两帧 ProcessState（warming / ready）。
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);

        await probe.WriteFrameAsync(FrameSessionOpen, SessionOpenJson(SessionId, version: 2))
            .ConfigureAwait(false);

        var (failedType, failedPayload) = await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(FrameFailed, failedType, "版本不匹配应先回 0x97 Failed");
        using (var doc = JsonDocument.Parse(failedPayload))
        {
            Assert.AreEqual(2005, doc.RootElement.GetProperty("code").GetInt32(), "错误码应为 2005");
            Assert.IsFalse(doc.RootElement.GetProperty("recoverable").GetBoolean(), "recoverable 应为 false");
        }

        var (closedType, closedPayload) = await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(FrameClosed, closedType, "Failed 之后应回 0x98 Closed");
        using (var doc = JsonDocument.Parse(closedPayload))
        {
            Assert.AreEqual("failed", doc.RootElement.GetProperty("reason").GetString(), "reason 应为 failed");
        }

        // 会话失败不杀进程：再发合法 open，应能重新进入 Ready。
        await probe.WriteFrameAsync(FrameSessionOpen, SessionOpenJson(SessionId))
            .ConfigureAwait(false);

        var (readyType, readyPayload) = await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(FrameReady, readyType, "失败后进程存活，合法 open 应回 0x91 Ready");
        using (var doc = JsonDocument.Parse(readyPayload))
        {
            Assert.AreEqual(SessionId, doc.RootElement.GetProperty("sessionId").GetString(), "sessionId 应原样回显");
        }
    }

    /// <summary>
    /// open 后发 2 帧 InputAudio 再发 0x15 SessionClose（reason=stopped），
    /// 应收到 0x98 Closed：reason=completed、inputDropped=2
    /// （首版不消费音频，入站帧全部计入丢弃，05 §4）。
    /// </summary>
    [TestMethod]
    public async Task SessionClose_ReturnsClosedWithCounts()
    {
        using var probe = new ServeProbe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // 读掉启动的两帧 ProcessState（warming / ready）。
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);

        await probe.WriteFrameAsync(FrameSessionOpen, SessionOpenJson(SessionId))
            .ConfigureAwait(false);
        var (readyType, _) = await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(FrameReady, readyType, "前置：合法 open 应回 0x91 Ready");

        await probe.WriteFrameAsync(FrameInputAudio, InputAudioFrame(SessionId)).ConfigureAwait(false);
        await probe.WriteFrameAsync(FrameInputAudio, InputAudioFrame(SessionId)).ConfigureAwait(false);

        var closeJson = "{\"sessionId\":\"" + SessionId + "\",\"reason\":\"stopped\"}";
        await probe.WriteFrameAsync(FrameSessionClose, Encoding.UTF8.GetBytes(closeJson))
            .ConfigureAwait(false);

        var (type, payload) = await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(FrameClosed, type, "SessionClose 应回 0x98 Closed");
        using var doc = JsonDocument.Parse(payload);
        Assert.AreEqual("completed", doc.RootElement.GetProperty("reason").GetString(), "主动关闭 reason 应为 completed");
        Assert.AreEqual(2, doc.RootElement.GetProperty("inputDropped").GetInt32(), "inputDropped 应为 2");
    }

    /// <summary>
    /// 进程 ready 后关闭 stdin（EOF），serve 应自行优雅退出且退出码为 0（05 §3）。
    /// 通过夹具公开的 Stdin / Process 属性验证 EOF 退出（嵌套类 private 字段对外层类不可见）。
    /// </summary>
    [TestMethod]
    public async Task StdinEof_ExitsZero()
    {
        using var probe = new ServeProbe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // 读掉启动的两帧 ProcessState（warming / ready）。
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);

        probe.Stdin.Close();

        await probe.Process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(0, probe.Process.ExitCode, "stdin EOF 后应以退出码 0 结束");
    }

    /// <summary>
    /// 连发 3 帧未知类型 0x7F（各带 8 字节载荷）后再发 Ping，
    /// 应仍能收到 0x99 Pong：未知帧按长度跳过、不中断解析（05 §3 前向兼容）。
    /// </summary>
    [TestMethod]
    public async Task UnknownFrames_SkipThenKnownStillWorks()
    {
        using var probe = new ServeProbe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // 读掉启动的两帧 ProcessState（warming / ready）。
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);

        var junk = new byte[8];
        for (var i = 0; i < 3; i++)
        {
            await probe.WriteFrameAsync(FrameUnknown, junk).ConfigureAwait(false);
        }

        await probe.WriteFrameAsync(FramePing, []).ConfigureAwait(false);

        var (type, payload) = await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(FramePong, type, "未知帧应被跳过，Ping 仍应回 0x99 Pong");
        Assert.AreEqual(0, payload.Length, "Pong 载荷应为空");
    }
}