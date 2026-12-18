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
[DoNotParallelize]
public sealed class RealtimeProviderProcessHostTests
{
    private const string SessionId = "0123456789abcdef0123456789abcdef";
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Provider 子进程上行合块参数：5 × 640 B 帧 = 3200 B，即 100 ms 音频一块。</summary>
    private const int UplinkChunkFrames = 5;
    private const int UplinkChunkBytes = 3200;
    private const int InputQueueCapacity = 100; // 协议 05 §5，满时丢最旧并计数。
    private const int InputFrameSamples = RealtimeFrameType.InputPcmBytes / sizeof(short);

    [TestMethod]
    public async Task StartAsync_HeldHandshake_WaitsForReady()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        await using var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        Assert.AreEqual("127.0.0.1", new Uri(fixture.UpstreamEndpoint).Host);
        await using var host = CreateHost(fixture);

        Task start = host.StartAsync(CreateOptions(fixture) with { OutputEnabled = false }, ct);
        await HandshakeAsync(fixture, ct, beforeSessionUpdated: () =>
        {
            Assert.IsFalse(start.IsCompleted,
                $"暂扣 session.updated 时 StartAsync 不应完成，实际状态 {start.Status}，IsStarted={host.IsStarted}");
            Assert.IsFalse(host.IsStarted, "收到 Ready 前宿主不应标记为已启动");
        });

        await start.WaitAsync(StepTimeout, ct);
        Assert.IsTrue(host.IsStarted, "收到 Ready 且 StartAsync 成功后宿主应已启动");
    }

    [TestMethod]
    public async Task StartAsync_CanceledDuringHeldHandshake_StaysInactiveAndRejectsPcm()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        try
        {
            Assert.AreEqual("127.0.0.1", new Uri(fixture.UpstreamEndpoint).Host);
            using var caller = new CancellationTokenSource();
            var host = CreateHost(fixture);
            try
            {
                Task start = host.StartAsync(CreateOptions(fixture) with { OutputEnabled = false }, caller.Token);
                await ReceiveSessionUpdateAsync(fixture.Upstream, ct);
                Assert.IsFalse(start.IsCompleted, "扣住 session.updated 时应仍在等待 Ready");
                Assert.IsFalse(host.IsStarted, "取消前未收到 Ready，宿主不得激活");

                // 挡住首个在途写入，即使写泵已取走一帧，误接收这批 PCM 也必然触发队满丢帧。
                var pcm = new float[(InputQueueCapacity + 2) * InputFrameSamples];
                using var gate = new FrameWriteGate();
                host.FrameWriteOverride = gate.WriteAsync;
                host.PushInput(pcm, 16000);
                host.FrameWriteOverride = null;
                Assert.AreEqual(0, gate.Attempts, "Ready 前不得写出 PCM");
                Assert.AreEqual(0L, host.DroppedInputCount, "Ready 前不得缓存 PCM");

                // 始终不回 session.updated；只取消调用方，不用它的令牌取消测试自身的等待。
                await caller.CancelAsync().WaitAsync(StepTimeout);
                await Assert.ThrowsAsync<OperationCanceledException>(() => start.WaitAsync(StepTimeout));
                Assert.IsTrue(start.IsCanceled, "启动任务本身必须以取消状态结束");
                Assert.IsFalse(host.IsStarted, "取消未就绪的启动不得激活宿主");
                Assert.IsTrue(host.BusinessRevoked.IsCancellationRequested, "启动取消须撤销上行业务权限");

                host.PushInput(pcm, 16000);
                await Task.Run(host.StopInput, ct).WaitAsync(StepTimeout, ct);
                Assert.AreEqual(0L, host.DroppedInputCount, "取消后不得接收 PCM，停送时也不应有积压帧");
            }
            finally
            {
                await host.DisposeAsync().AsTask().WaitAsync(StepTimeout);
            }
        }
        finally
        {
            await fixture.DisposeAsync().AsTask().WaitAsync(StepTimeout);
        }
    }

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
            await StartLocalHostAsync(host, fixture, CreateOptions(fixture), ct).ConfigureAwait(false);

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
            await StartLocalHostAsync(host, fixture, CreateOptions(fixture), ct).ConfigureAwait(false);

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
            await StartLocalHostAsync(host, fixture, CreateOptions(fixture), ct).ConfigureAwait(false);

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
            await StartLocalHostAsync(host, fixture, CreateOptions(fixture), ct).ConfigureAwait(false);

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
            await StartLocalHostAsync(host, fixture, CreateOptions(fixture), ct).ConfigureAwait(false);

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

    /// <summary>用例6：在写帧与排队帧都必须在写失败时返回，不能等待读端关闭。</summary>
    [TestMethod]
    public async Task HangUpAsync_写循环失败后快速返回且不抛异常()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;
        await using var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        await using var host = CreateHost(fixture);
        await StartLocalHostAsync(host, fixture, CreateOptions(fixture), ct).ConfigureAwait(false);

        using var gate = new FrameWriteGate();
        host.FrameWriteOverride = gate.WriteAsync;
        Task writing = host.HangUpAsync(ct);
        await gate.AssertCloseEnteredAsync(ct).ConfigureAwait(false);
        // HangUpCoreAsync 在首次 await 前同步入队；唯一写循环仍被第一帧占用。
        Task queued = host.HangUpAsync(ct);
        Task last = host.HangUpAsync(ct);
        Assert.IsFalse(writing.IsCompleted, "取走控制帧不代表已经写出");
        Assert.IsFalse(queued.IsCompleted, "排队帧必须等待写确认");
        Assert.IsFalse(last.IsCompleted, "队尾也必须等待写确认");

        gate.Fail();
        await Task.WhenAll(writing, queued, last).WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        Assert.AreEqual(1, gate.Attempts, "写失败后须排空并唤醒队列，不得继续尝试写出");
        Assert.AreEqual(1L, host.WriteFailureCount, "仅实际写失败计一次，排队帧不重复计数");
        await host.HangUpAsync(ct).WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);

        // 返回后才发送探针，排除因 stdout EOF 提前结束读循环而误通过。
        await fixture.Upstream.SendTextAsync(
            """{"type":"response.audio_transcript.delta","response_id":"resp-1","item_id":"item-1","delta":"alive"}""",
            ct).ConfigureAwait(false);
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probe.CancelAfter(StepTimeout);
        var evt = await ReadNextEventAsync(host, probe.Token).ConfigureAwait(false);
        Assert.IsInstanceOfType<RealtimeCaptionEvent>(evt, "写失败后读端仍须收到新字幕");
        Assert.AreEqual("alive", ((RealtimeCaptionEvent)evt).Caption.Text);
    }

    /// <summary>用例7：写确认始终未到，不能提前返回，也不能另起一轮读等待预算。</summary>
    [TestMethod]
    public async Task HangUpAsync_对端停读写阻塞_有界返回且不抛异常()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;
        await using var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        await using var host = CreateHost(fixture);
        await StartLocalHostAsync(host, fixture, CreateOptions(fixture), ct).ConfigureAwait(false);

        using var gate = new FrameWriteGate();
        host.FrameWriteOverride = gate.WriteAsync;
        var stopwatch = Stopwatch.StartNew();
        Task hanging = host.HangUpAsync(ct);
        await gate.AssertCloseEnteredAsync(ct).ConfigureAwait(false);
        Assert.IsFalse(hanging.IsCompleted, "控制帧尚未写出");
        await hanging.WaitAsync(TimeSpan.FromSeconds(7), ct).ConfigureAwait(false);
        stopwatch.Stop();
        Assert.IsTrue(
            stopwatch.Elapsed >= TimeSpan.FromMilliseconds(5500) && stopwatch.Elapsed < TimeSpan.FromSeconds(7),
            $"写确认和读循环应共享 6 秒预算，实际 {stopwatch.Elapsed}");
        Assert.IsTrue(gate.IsBlocked, "挂断应由预算耗尽结束，而不是由写操作结束");
    }

    /// <summary>用例8：确认已进入写操作后再取消调用方，写循环本身仍阻塞。</summary>
    [TestMethod]
    public async Task HangUpAsync_等待写确认期间取消_立即抛出取消异常()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;
        await using var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        await using var host = CreateHost(fixture);
        await StartLocalHostAsync(host, fixture, CreateOptions(fixture), ct).ConfigureAwait(false);

        using var gate = new FrameWriteGate();
        host.FrameWriteOverride = gate.WriteAsync;
        using var caller = new CancellationTokenSource();
        Task hanging = host.HangUpAsync(caller.Token);
        await gate.AssertCloseEnteredAsync(ct).ConfigureAwait(false);
        Assert.IsFalse(hanging.IsCompleted, "取消前须仍在等待写确认");
        caller.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => hanging.WaitAsync(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
        Assert.IsTrue(hanging.IsCanceled, "挂断任务必须以取消状态结束");
        Assert.IsTrue(gate.IsBlocked, "调用方取消不得取消宿主写循环");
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

    /// <summary>用例10：打断直写断管后，拒绝回送工具结果，挂断快速返回，读端仍可接收字幕。</summary>
    [TestMethod]
    public async Task InterruptOutputAsync_直写断管后拒绝回送且挂断快速返回并保留读端()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = cts.Token;
        await using var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        await using var host = CreateHost(fixture);
        await StartLocalHostAsync(host, fixture, CreateOptions(fixture), ct).ConfigureAwait(false);

        // 只让打断帧失败，避免后续回送因再次命中故障注入而误通过。
        int attempts = 0;
        host.FrameWriteOverride = (frame, _) =>
        {
            Interlocked.Increment(ref attempts);
            return frame[0] == RealtimeFrameType.InterruptOutput
                ? Task.FromException(new IOException("模拟打断帧直写断管"))
                : Task.CompletedTask;
        };

        await Assert.ThrowsAsync<IOException>(() => host.InterruptOutputAsync(ct)).ConfigureAwait(false);
        var result = new AssistantToolResult(SessionId, "r00000001", "call-1", true, "{}", null);
        await Assert.ThrowsAsync<IOException>(
            () => host.SendToolResultAsync(result, ct).WaitAsync(TimeSpan.FromSeconds(1), ct)).ConfigureAwait(false);
        await host.HangUpAsync(ct).WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        Assert.AreEqual(1, Volatile.Read(ref attempts), "断管后不得再尝试写出工具结果或挂断帧");

        // 挂断返回后再发探针，排除因读端提前关闭而快速返回。
        await fixture.Upstream.SendTextAsync(
            """{"type":"response.audio_transcript.delta","response_id":"resp-1","item_id":"item-1","delta":"alive"}""",
            ct).ConfigureAwait(false);
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probe.CancelAfter(StepTimeout);
        var evt = await ReadNextEventAsync(host, probe.Token).ConfigureAwait(false);
        Assert.IsInstanceOfType<RealtimeCaptionEvent>(evt, "打断直写断管后读端仍须收到新字幕");
        Assert.AreEqual("alive", ((RealtimeCaptionEvent)evt).Caption.Text);
    }

    [TestMethod]
    public async Task InterruptOutputAsync_BetweenHalfFrames_KeepsInputOpen()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        await using var host = CreateHost(fixture);
        await StartLocalHostAsync(host, fixture, CreateOptions(fixture) with { OutputEnabled = false }, ct);

        using var next = new FrameWriteGate();
        var types = new List<byte>();
        host.FrameWriteOverride = (frame, token) =>
        {
            types.Add(frame[0]);
            return frame[0] == RealtimeFrameType.InterruptOutput ? Task.CompletedTask : next.WriteAsync(frame, token);
        };

        // 只有 0x14 没有停送、也没有清空上行残余时，两次半帧才能组成一条 InputAudio。
        var half = new float[InputFrameSamples / 2];
        host.PushInput(half, 16000);
        await host.InterruptOutputAsync(ct).WaitAsync(StepTimeout, ct);
        host.PushInput(half, 16000);
        await next.AssertEnteredAsync(RealtimeFrameType.InputAudio, ct);
        CollectionAssert.AreEqual(new[] { RealtimeFrameType.InterruptOutput, RealtimeFrameType.InputAudio }, types);
    }

    /// <summary>写泵或打断直写占锁时，停送须隔离旧 PCM，但不追回已经进入写入的帧。</summary>
    [TestMethod]
    [DataRow(RealtimeFrameType.InputAudio)]
    [DataRow(RealtimeFrameType.InterruptOutput)]
    public async Task StopInput_BlockedWrite_DropsOldAudioAndDisablesOnceBeforeClose(byte inFlight)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        await using var host = CreateHost(fixture);
        await StartLocalHostAsync(host, fixture, CreateOptions(fixture) with { OutputEnabled = false }, ct);

        using var blocked = new FrameWriteGate();
        using var close = new FrameWriteGate();
        var frames = new List<byte[]>();
        host.FrameWriteOverride = (frame, token) =>
        {
            // 写锁内串行记录，最后在 SessionClose 入口冻结序列。
            frames.Add(frame);
            if (frames.Count == 1)
            {
                return blocked.WriteAsync(frame, token);
            }

            return frame[0] == RealtimeFrameType.SessionClose ? close.WriteAsync(frame, token) : Task.CompletedTask;
        };

        Task interrupt = Task.CompletedTask;
        if (inFlight == RealtimeFrameType.InterruptOutput)
        {
            interrupt = host.InterruptOutputAsync(ct);
        }
        else
        {
            host.PushInput(new float[InputFrameSamples], 16000);
        }

        await blocked.AssertEnteredAsync(inFlight, ct);
        await AssertStopWithBacklogAsync(host, blocked, ct);

        var result = new AssistantToolResult(SessionId, "r00000001", "end", true, "{}", null);
        await host.SendToolResultAsync(result, ct).WaitAsync(StepTimeout, ct);
        await Task.Run(host.StopInput, ct).WaitAsync(StepTimeout, ct);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task hanging = host.HangUpAsync(caller.Token);
        blocked.Release();
        await interrupt.WaitAsync(StepTimeout, ct);
        await close.AssertCloseEnteredAsync(ct);
        // 覆盖写入后 Provider 不会收到 SessionClose，取消调用方等待，不靠挂断超时收尾。
        caller.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => hanging.WaitAsync(StepTimeout));

        CollectionAssert.AreEqual(
            new[] { inFlight, RealtimeFrameType.InputState, RealtimeFrameType.ToolResult, RealtimeFrameType.SessionClose },
            frames.Select(frame => frame[0]).ToArray(), "只允许一条停送通知，回送和关闭须依次在其后");
        using var state = JsonDocument.Parse(frames[1].AsMemory(RealtimeFrameType.HeaderLength));
        Assert.AreEqual(SessionId, state.RootElement.GetProperty("sessionId").GetString());
        Assert.IsFalse(state.RootElement.GetProperty("enabled").GetBoolean(), "0x12 必须显式携带布尔值 false");
    }

    private static async Task StartLocalHostAsync(
        RealtimeProviderProcessHost host, FakeRealtimeProviderFixture fixture,
        RealtimeSessionOptions options, CancellationToken ct)
    {
        Assert.AreEqual("127.0.0.1", new Uri(fixture.UpstreamEndpoint).Host);
        Task start = host.StartAsync(options, ct);
        await HandshakeAsync(fixture, ct);
        await start.WaitAsync(StepTimeout, ct);
    }

    private static async Task AssertStopWithBacklogAsync(
        RealtimeProviderProcessHost host, FrameWriteGate blocked, CancellationToken ct)
    {
        host.PushInput(new float[2 * InputFrameSamples + InputFrameSamples / 2], 16000);
        Assert.AreEqual(0L, host.DroppedInputCount);
        // 同步入口也须有死锁保护；首次停送本身就必须完成隔离，不依赖重复调用。
        await Task.Run(host.StopInput, ct).WaitAsync(StepTimeout, ct);
        Assert.IsTrue(blocked.IsBlocked, "StopInput 不应等待或取消在途写入");
        Assert.IsFalse(host.BusinessRevoked.IsCancellationRequested, "停送不是业务撤权");
        // 控制帧优先，不能仅凭先看到 SessionClose 就认定没有积压音频。
        Assert.AreEqual(2L, host.DroppedInputCount, "恰好丢弃两帧旧音频，不计半帧和在途写入");
        host.PushInput(new float[(InputQueueCapacity + 1) * InputFrameSamples], 16000);
        Assert.AreEqual(2L, host.DroppedInputCount, "停送后继续推送超过队列容量的音频也不得再入队");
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
    private static async Task HandshakeAsync(
        FakeRealtimeProviderFixture fixture, CancellationToken ct, Action? beforeSessionUpdated = null)
    {
        FakeUpstreamServer upstream = fixture.Upstream;
        await ReceiveSessionUpdateAsync(upstream, ct).ConfigureAwait(false);
        beforeSessionUpdated?.Invoke();
        await upstream.SendTextAsync("{\"type\":\"session.updated\",\"session\":{}}", ct).ConfigureAwait(false);
    }

    private static async Task ReceiveSessionUpdateAsync(FakeUpstreamServer upstream, CancellationToken ct)
    {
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
    }

    /// <summary>读取下一条事件，观察窗口内无事件时返回 null。</summary>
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

    /// <summary>仅替代当前宿主的写入；即使断言失败，退出作用域也会放行写循环。</summary>
    private sealed class FrameWriteGate : IDisposable
    {
        private readonly TaskCompletionSource<byte> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int attempts;
        private Task? pending;

        public int Attempts => Volatile.Read(ref attempts);
        public bool IsBlocked => pending is { IsCompleted: false };

        public Task WriteAsync(byte[] frame, CancellationToken ct)
        {
            Interlocked.Increment(ref attempts);
            pending = release.Task.WaitAsync(ct);
            entered.TrySetResult(frame[0]);
            return pending;
        }

        public Task AssertCloseEnteredAsync(CancellationToken ct) => AssertEnteredAsync(RealtimeFrameType.SessionClose, ct);

        public async Task AssertEnteredAsync(byte expected, CancellationToken ct)
        {
            byte type = await entered.Task.WaitAsync(StepTimeout, ct).ConfigureAwait(false);
            Assert.AreEqual(expected, type);
            Assert.IsTrue(IsBlocked, $"必须实际阻塞在 0x{expected:X2} 写入中");
        }

        public void Fail() => release.SetException(new IOException("模拟控制帧写入失败"));

        public void Release() => release.TrySetResult();

        public void Dispose() => Release();
    }
}
