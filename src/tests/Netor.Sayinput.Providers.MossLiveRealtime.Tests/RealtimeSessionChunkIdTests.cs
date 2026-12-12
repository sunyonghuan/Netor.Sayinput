using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

/// <summary>
/// response.audio.context 的 chunk_id 形态回归分册（G-4 缺陷 1）：
/// MOSS 实测下行 chunk_id 为字符串（"1"…"80"），历史实现直接对 String 调
/// JsonElement.TryGetInt64() 会抛 InvalidOperationException，使接收循环在首个
/// response.audio.context 崩溃死亡，后续所有事件（字幕、音频、终态）全部丢失，
/// 会话静默 30 秒超时。
/// 本分册固化「字符串 chunk_id 不得中断接收循环」这一契约，防止回归。
/// </summary>
public sealed partial class RealtimeSessionFrameTests
{
    /// <summary>下行 Caption（05 §4，字幕帧）。</summary>
    private const byte FrameCaption = 0x93;

    /// <summary>
    /// 用例：握手后上游先下发字符串型 chunk_id 的 response.audio.context，
    /// 再下发 output.transcript.done。
    /// 断言：必须收到 0x93 Caption 帧且文本正确。
    /// 若 context 解析抛异常导致接收循环死亡，则字幕事件永远收不到，本用例失败。
    /// 断言不依赖音频输出设备，可在无声卡环境稳定运行。
    /// </summary>
    [TestMethod]
    public async Task StringChunkId_AudioContext_KeepsReceiveLoopAlive()
    {
        const string replyText = "字符串块号不应中断接收";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = await FakeUpstreamServer.StartAsync(cts.Token);
        var config = WriteConfig(server.Endpoint);
        try
        {
            using var probe = new ServeProbe(config);
            await HandshakeAsync(probe, server, cts.Token);

            // 字符串型 chunk_id：历史崩溃触发形态。修复前接收循环会在此处异常终止。
            await server.SendTextAsync(
                "{\"action\":\"response.audio.context\",\"data\":{\"chunk_id\":\"1\",\"run_id\":\"run-test-1\",\"turn_id\":\"1\"}}",
                cts.Token);

            // 紧随其后的字幕终稿：只有接收循环仍存活才会被处理并写出 Caption 帧。
            await server.SendTextAsync(
                "{\"action\":\"output.transcript.done\",\"data\":{\"run_id\":\"run-test-1\",\"turn_id\":\"1\",\"text\":\"" + replyText + "\"}}",
                cts.Token);

            var (type, payload) = await probe.ReadFrameAsync(cts.Token);
            Assert.AreNotEqual(FrameFailed, type, "字符串 chunk_id 不应导致崩溃上报 Failed 帧");
            Assert.AreEqual(FrameCaption, type, "字符串 chunk_id 之后应仍能产出字幕帧");

            using var document = JsonDocument.Parse(payload);
            Assert.AreEqual(replyText, document.RootElement.GetProperty("text").GetString(),
                "字幕文本应原样透传");
        }
        finally
        {
            DeleteConfig(config);
        }
    }
}
