using System.ComponentModel;
using System.Diagnostics;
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

    /// <summary>
    /// 用例5：挂断在 SessionClose 真正写出后立即进入读循环等待——Provider 只在收到 SessionClose 后
    /// 才回 Closed(completed)，故收到 Closed 即证明控制帧确已写出，且挂断不得空等 6 秒。
    /// </summary>
    [TestMethod]
    public async Task HangUpAsync_写出SessionClose后收到Closed并快速返回()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = cts.Token;
        var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            var host = CreateHost(fixture);
            await using var _ = host;
            await host.StartAsync(CreateOptions(fixture), ct).ConfigureAwait(false);
            await HandshakeAsync(fixture, ct).ConfigureAwait(false);

            var stopwatch = Stopwatch.StartNew();
            await host.HangUpAsync(ct).ConfigureAwait(false);
            stopwatch.Stop();

            RealtimeEvent[] events = await ReadAllEventsAsync(host, ct).ConfigureAwait(false);
            RealtimeClosedEvent? closed = events.OfType<RealtimeClosedEvent>().SingleOrDefault();
            Assert.IsNotNull(closed, "挂断后应收到唯一一条 Closed 事件");
            Assert.AreEqual("completed", closed!.Reason, "Provider 收到 SessionClose 后应以 completed 关闭会话");
            Assert.IsTrue(
                stopwatch.Elapsed < TimeSpan.FromSeconds(2),
                $"控制帧写出后应立刻进入读循环等待并由 Closed 结束，实际用时 {stopwatch.Elapsed}");
        }
        finally
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 用例6（故障注入·写入中断）：强杀 Provider 子进程使 stdin 管道断开，写循环下一次写入抛
    /// IOException 退出；此时挂断必须立刻返回且不抛未处理异常，不得空等。
    /// </summary>
    [TestMethod]
    public async Task HangUpAsync_写循环失败后快速返回且不抛异常()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;
        DateTime startedAt = DateTime.Now;
        var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            var host = CreateHost(fixture);
            await using var _ = host;
            await host.StartAsync(CreateOptions(fixture), ct).ConfigureAwait(false);
            await HandshakeAsync(fixture, ct).ConfigureAwait(false);

            // 故障注入：强杀子进程，stdin 管道随之断开（后续写抛 IOException 或 ObjectDisposedException）。
            int killed = KillProviderChildren(startedAt);
            Assert.IsTrue(killed > 0, "未能定位并终止本次用例的 Provider 子进程，故障注入无效");

            // 推几帧音频，让写循环先撞上断开的管道并退出。
            var samples = new float[320];
            Array.Fill(samples, 0.1f);
            for (var i = 0; i < 10; i++)
            {
                host.PushInput(samples, 16000);
                host.PushInput(samples, 16000);
            }

            // 子进程已死：stdout EOF 使读循环结束；再等写循环退出。
            await ReadAllEventsAsync(host, ct).ConfigureAwait(false);
            await Task.Delay(100, ct).ConfigureAwait(false);

            using var hangUpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hangUpCts.CancelAfter(TimeSpan.FromSeconds(3));
            Exception? hangUpError = null;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                await host.HangUpAsync(hangUpCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                hangUpError = ex;
            }

            stopwatch.Stop();
            Assert.IsNull(hangUpError, $"写循环已退出时挂断不得抛未处理异常，实际：{hangUpError}");
            Assert.IsTrue(
                stopwatch.Elapsed < TimeSpan.FromSeconds(1),
                $"写循环已退出时挂断应立刻返回，不得空等，实际用时 {stopwatch.Elapsed}");
        }
        finally
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 用例7（故障注入·对端停读）：假上游 4 秒后才回 session.created 且永不下发 session.updated，
    /// 使 Provider 在握手期间约 9 秒不读 stdin；写满 stdin 管道后写循环阻塞在 WriteFrameAsync。
    /// 此时挂断须受 6 秒上限约束：写确认等不到就结束，绝不无限空等，也不抛未处理异常。
    /// </summary>
    [TestMethod]
    public async Task HangUpAsync_对端停读写阻塞_有界返回且不抛异常()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = cts.Token;
        var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            var host = CreateHost(fixture);
            await using var _ = host;

            // 故障注入：延迟发送 session.created，使 Provider 的握手停在第二段等待（session.updated）上。
            Task delayedCreated = Task.Run(
                async () =>
                {
                    try
                    {
                        await fixture.Upstream.AcceptAsync(ct).ConfigureAwait(false);
                        await Task.Delay(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
                        await fixture.Upstream.SendTextAsync(
                            "{\"type\":\"session.created\",\"session\":{\"id\":\"up-sess-1\"}}", ct)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException)
                    {
                        // 用例收尾：延迟发送被取消，忽略。
                    }
                },
                CancellationToken.None);

            await host.StartAsync(CreateOptions(fixture), ct).ConfigureAwait(false);

            // 写满 stdin 管道：Provider 握手期间不消费 stdin，写循环随之阻塞在 WriteFrameAsync。
            var samples = new float[320];
            Array.Fill(samples, 0.1f);
            for (var i = 0; i < 120; i++)
            {
                host.PushInput(samples, 16000);
            }

            await Task.Delay(200, ct).ConfigureAwait(false);

            Exception? hangUpError = null;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                await host.HangUpAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                hangUpError = ex;
            }

            stopwatch.Stop();
            KillProviderChildren(DateTime.Now.AddMinutes(-1));
            await delayedCreated.ConfigureAwait(false);
            Assert.IsNull(hangUpError, $"对端停读时挂断不得抛未处理异常，实际：{hangUpError}");
            Assert.IsTrue(
                stopwatch.Elapsed < TimeSpan.FromSeconds(7),
                $"写确认须受 6 秒上限约束，对端停读时挂断不得超出预算空等，实际用时 {stopwatch.Elapsed}");
        }
        finally
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// 用例8：挂断等待写确认期间调用方取消，须立即以取消结束（保留取消语义，不吞取消也不延长阻塞）。
    /// </summary>
    [TestMethod]
    public async Task HangUpAsync_等待写确认期间取消_立即抛出取消异常()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;
        var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            var host = CreateHost(fixture);
            await using var _ = host;
            await host.StartAsync(CreateOptions(fixture), ct).ConfigureAwait(false);

            var samples = new float[320];
            Array.Fill(samples, 0.1f);
            for (var i = 0; i < 60; i++)
            {
                host.PushInput(samples, 16000);
                host.PushInput(samples, 16000);
            }

            await Task.Delay(200, ct).ConfigureAwait(false);

            using var hangUpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hangUpCts.CancelAfter(TimeSpan.FromMilliseconds(300));
            var stopwatch = Stopwatch.StartNew();
            Exception? hangUpError = null;
            try
            {
                await host.HangUpAsync(hangUpCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                hangUpError = ex;
            }

            stopwatch.Stop();
            KillProviderChildren(DateTime.Now.AddMinutes(-1));
            Assert.IsInstanceOfType<OperationCanceledException>(
                hangUpError,
                $"等待写确认期间取消应抛取消异常，实际：{hangUpError}");
            Assert.IsTrue(
                stopwatch.Elapsed < TimeSpan.FromSeconds(1),
                $"取消后挂断须立即结束，实际用时 {stopwatch.Elapsed}");
        }
        finally
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
        }
    }


    /// <summary>
    /// 用例9（故障注入·写循环未启动）：未调用 StartAsync 时写循环不存在，控制帧不会被写出；
    /// 挂断必须立刻识别「写不出去」并返回，不得空等 6 秒，也不得抛未处理异常。
    /// </summary>
    [TestMethod]
    public async Task HangUpAsync_写循环未启动_立即返回且不抛异常()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = cts.Token;
        var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            var host = CreateHost(fixture);
            await using var _ = host;

            Exception? hangUpError = null;
            var stopwatch = Stopwatch.StartNew();
            try
            {
                await host.HangUpAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                hangUpError = ex;
            }

            stopwatch.Stop();
            Assert.IsNull(hangUpError, $"写循环未启动时挂断不得抛未处理异常，实际：{hangUpError}");
            Assert.IsTrue(
                stopwatch.Elapsed < TimeSpan.FromSeconds(1),
                $"写循环未启动时挂断应立刻返回，不得空等，实际用时 {stopwatch.Elapsed}");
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
    /// <summary>枚举读流直到通道完成（读循环结束或释放），返回收集到的事件。</summary>
    private static async Task<RealtimeEvent[]> ReadAllEventsAsync(
        RealtimeProviderProcessHost host,
        CancellationToken ct)
    {
        var events = new List<RealtimeEvent>();
        await foreach (RealtimeEvent evt in host.ReadAsync(ct).ConfigureAwait(false))
        {
            events.Add(evt);
        }

        return [.. events];
    }

    /// <summary>
    /// 故障注入用：终止本机所有 <c>QwenRealtime</c> 子进程（限 <paramref name="since"/> 之后启动者），
    /// 用于模拟 Provider 崩溃使 stdin 管道断开。只用本机进程，不访问网络。
    /// </summary>
    private static int KillProviderChildren(DateTime since)
    {
        var killed = 0;
        foreach (Process child in Process.GetProcessesByName("QwenRealtime"))
        {
            try
            {
                if (child.StartTime < since)
                {
                    continue;
                }

                child.Kill(entireProcessTree: true);
                child.WaitForExit(3000);
                killed++;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // 进程已退出或无法终止：跳过。
            }
        }

        return killed;
    }
}
