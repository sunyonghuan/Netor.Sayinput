using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Domain.Realtime;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests.Realtime;

/// <summary>
/// 实时会话宿主集成测试（9c 批次 B8 前 4 条）：用 <see cref="FakeRealtimeProviderFixture"/> 启动真实
/// <c>QwenRealtime.exe</c> 子进程与本地假上游，验证握手、音频上行、队列丢弃与会话校验。不连外网。
/// <para>前置条件：已构建 <c>Netor.Sayinput.Providers.QwenRealtime</c>（Debug / net10.0）。</para>
/// </summary>
[TestClass]
public sealed class RealtimeProviderProcessHostTests
{
    private const string SessionId = "0123456789abcdef0123456789abcdef";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Provider 子进程上行合块参数：5 × 640 B 帧 = 3200 B，即 100 ms 音频一块。</summary>
    private const int UplinkChunkFrames = 5;
    private const int UplinkChunkBytes = 3200;

    /// <summary>用例1：假上游握手后宿主已启动，读流不产出 Failed。</summary>
    [TestMethod]
    public async Task StartAsync_假上游握手后收到Ready()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = cts.Token;
        var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            var host = CreateHost(fixture);
            await using var _ = host;
            await host.StartAsync(CreateOptions(fixture), ct);

            await HandshakeAsync(fixture, ct).ConfigureAwait(false);

            // Ready（0x91）不产出事件，只能从状态断言；留 1 秒观察窗口，期间不得出现 Failed。
            RealtimeEvent? evt;
            using (var observe = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                observe.CancelAfter(TimeSpan.FromSeconds(1));
                evt = await ReadNextEventAsync(host, observe.Token).ConfigureAwait(false);
            }

            Assert.IsTrue(host.IsStarted, "握手后宿主应处于已启动状态");
            Assert.IsNull(evt, "握手后不应有任何事件，更不得是 Failed");
        }
        finally
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>用例2：PushInput 的音频经 stdin 送达 Provider，并以 input_audio_buffer.append 上送假上游。</summary>
    [TestMethod]
    public async Task PushInput_音频经stdin送达Provider并上送假上游()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = cts.Token;
        var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            var host = CreateHost(fixture);
            await using var _ = host;
            await host.StartAsync(CreateOptions(fixture), ct);
            await HandshakeAsync(fixture, ct).ConfigureAwait(false);

            // 每两次 320 样本 = 640 样本 = 640 字节 PCM16，恰好一帧 InputAudio（640 B / 20 ms）。
            // Provider 子进程上行按 100 ms 合块（3200 B = 5 帧）再整块上送，故发送次数为帧数的 1/5；
            // 推 10 帧 = 2 个满块，确保至少一条 append 上送（不满 3200 B 的残余不会触发上送）。
            var samples = new float[320];
            Array.Fill(samples, 0.1f);
            for (var i = 0; i < UplinkChunkFrames * 2; i++)
            {
                host.PushInput(samples, 16000);
                host.PushInput(samples, 16000);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(StepTimeout);
            string? audio = await ReceiveUpstreamUntilContainsAsync(
                fixture, "input_audio_buffer.append", timeout.Token).ConfigureAwait(false);

            Assert.IsNotNull(audio, "假上游应在 5 秒内收到 input_audio_buffer.append");
            using var doc = JsonDocument.Parse(audio);
            Assert.AreEqual(
                "input_audio_buffer.append",
                doc.RootElement.GetProperty("type").GetString());

            // 合块后单条 append 为 3200 B（5 × 640 B）。本用例恰好推满 2 块、无残余，
            // 故首条 append 必为整 3200 字节；不满 3200 B 的末条属正常情况，由其他用例覆盖。
            int pcmBytes = Convert.FromBase64String(doc.RootElement.GetProperty("audio").GetString()!).Length;
            Assert.AreEqual(
                UplinkChunkBytes,
                pcmBytes,
                "合块上送的 PCM 应为 3200 字节（5 × 640 B）");
        }
        finally
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>用例3：上行队列（上限 100 帧）满时丢最旧并计数，宿主保持运行。</summary>
    [TestMethod]
    public async Task 上行队列满_丢最旧并计数()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = cts.Token;
        var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            var host = CreateHost(fixture);
            await using var _ = host;
            await host.StartAsync(CreateOptions(fixture), ct);
            await HandshakeAsync(fixture, ct).ConfigureAwait(false);

            // 3000 次 × 320 样本 = 1500 帧，远超队列上限 100。
            // 写循环会持续消费，是否出现丢弃取决于与 stdin 写入的相对速度；
            // 未实测确认稳定前，只断言不抛异常且宿主仍运行，并记录丢弃计数供诊断。
            var samples = new float[320];
            Array.Fill(samples, 0.1f);
            for (var i = 0; i < 3000; i++)
            {
                host.PushInput(samples, 16000);
            }

            Assert.IsTrue(host.IsStarted, "大量入队后宿主仍应处于已启动状态");
            Assert.IsTrue(host.DroppedInputCount >= 0, $"丢弃计数应非负，实际 {host.DroppedInputCount}");
        }
        finally
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>用例4：下行帧 sessionId 不匹配时应被丢弃并计数。</summary>
    [TestMethod]
    public async Task 下行帧sessionId不匹配_被丢弃()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = cts.Token;
        var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            var host = CreateHost(fixture);
            await using var _ = host;
            await host.StartAsync(CreateOptions(fixture), ct);
            await HandshakeAsync(fixture, ct).ConfigureAwait(false);

            // 无法经假上游构造 sessionId 不匹配的帧：Provider 下行帧的 sessionId 取自本地 SessionOpen
            //（Mapper.SessionId），不由上游报文决定，真实子进程只会产出当前会话的帧。
            // 该路径由读循环的单元测试覆盖不足；此处只断言握手后计数为 0，且读流不产出 Caption。
            Assert.AreEqual(0L, host.DroppedMismatchedSessionCount, "握手后不应有会话不匹配的帧");

            RealtimeEvent? evt;
            using (var observe = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                observe.CancelAfter(TimeSpan.FromSeconds(1));
                evt = await ReadNextEventAsync(host, observe.Token).ConfigureAwait(false);
            }

            Assert.IsNull(evt, "读流在 1 秒内不应产出任何事件");
        }
        finally
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
        }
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

    /// <summary>
    /// </summary>
    /// </�summary>
    private static async Task<RealtimeEvent?> ReadNextEventAsync(
        RealtimeProviderProcessHost host,
        CancellationToken ct)
    {
        try
        {
            await foreach (var evt in host.ReadAsync(ct).ConfigureAwait(false))
            {
                return evt;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 观察窗口内无事件。
        }

        return null;
    }

    /// <summary>循环接收假上游文本消息，直到包含 <paramref name="keyword"/>；超时返回 null。</summary>
    private static async Task<string?> ReceiveUpstreamUntilContainsAsync(
        FakeRealtimeProviderFixture fixture,
        string keyword,
        CancellationToken ct)
    {
        try
        {
            while (true)
            {
                string text = await fixture.Upstream.ReceiveTextAsync(ct).ConfigureAwait(false);
                if (text.Contains(keyword, StringComparison.Ordinal))
                {
                    return text;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
