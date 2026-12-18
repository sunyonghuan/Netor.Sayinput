using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Domain.Realtime;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests.Realtime;

/// <summary>协议 05 §5：真实 Qwen 子进程、本机假上游，写门闩与事件消费者分别控制两侧积压。</summary>
[TestClass]
[DoNotParallelize]
public sealed class RealtimeProviderProcessHostBackpressureTests
{
    private const int Capacity = 256;
    private const string SessionId = "0123456789abcdef0123456789abcdef";
    private const string ToolCall = """
        {"type":"response.function_call_arguments.done","response_id":"resp-tool","call_id":"call-probe","name":"probe","arguments":"{}"}
        """;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    /// <summary>BT-01：占住写泵的媒体帧不占控制槽。恰好 256 项应全部写出，仍可正常挂断。</summary>
    [TestMethod]
    public Task SendToolResultAsync_AtCapacity_WritesInOrderAndClosesNormally() =>
        RunAsync(async (host, _, ct) =>
        {
            using var gate = new WriteGate(host);
            await gate.BlockAudioAsync(host, ct);
            await FillResultsAsync(host, Capacity, ct);
            var written = new List<byte[]>();
            var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.FrameWriteOverride = (frame, _) =>
            {
                written.Add(frame);
                if (written.Count == Capacity)
                {
                    drained.TrySetResult();
                }

                return Task.CompletedTask;
            };

            gate.Release();
            await drained.Task.WaitAsync(StepTimeout, ct);
            host.FrameWriteOverride = null;
            await host.HangUpAsync(ct).WaitAsync(StepTimeout, ct);
            var events = await ReadToEndAsync(host, ct);

            Assert.HasCount(Capacity, written, "满而未溢出时不能丢弃控制帧");
            for (var i = 0; i < Capacity; i++)
            {
                Assert.AreEqual(RealtimeFrameType.ToolResult, written[i][0]);
                using var json = JsonDocument.Parse(written[i].AsMemory(RealtimeFrameType.HeaderLength));
                Assert.AreEqual($"call-{i}", json.RootElement.GetProperty("callId").GetString(), $"控制帧 {i} 顺序错误");
            }

            Assert.HasCount(1, events, "正常挂断只应有 Provider 返回的 Closed");
            Assert.AreEqual(new RealtimeClosedEvent(SessionId, "completed"), events[0]);
        });

    /// <summary>BT-02：在写的挂断不算队列项；排队的挂断与 255 个工具结果共用 256 个槽位。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task ControlQueue_Item257_ReleasesWriterAndAllHangUps(bool overflowWithHangUp) =>
        RunAsync(async (host, _, ct) =>
        {
            using var gate = new WriteGate(host);
            Task writing = host.HangUpAsync(ct);
            await gate.WaitForAsync(RealtimeFrameType.SessionClose, ct);
            Task queued = host.HangUpAsync(ct);
            await FillResultsAsync(host, Capacity - 1, ct);
            Assert.IsFalse(writing.IsCompleted, "第 256 项不能提前结束正在写的挂断");
            Assert.IsFalse(queued.IsCompleted, "第 256 项不能提前结束排队挂断");
            Assert.IsTrue(host.IsStarted, "控制队列恰好满时仍可用");

            // 连同步阻塞也纳入上限；不放写门闩、不取消调用方，不靠挂断自身的 6 秒超时。
            Task overflow = Task.Run(() => overflowWithHangUp
                ? host.HangUpAsync(ct)
                : SendResultAsync(host, Capacity, ct), ct);

            await AssertSaturationAsync(host, gate, 0, ct, overflow, writing, queued);
        });

    /// <summary>BT-03：无人消费时第 257 条触发终结。夹入工具时，它也占一个事件槽，失效后不能再交给上层执行。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task ReadAsync_Item257_DrainsOnlyAcceptedCaptionsBeforeFatal(bool includeTool) =>
        RunAsync(async (host, upstream, ct) =>
        {
            // 用同一报文做正对照，防止伪造了 Provider 根本不会映射的工具请求。
            await upstream.SendTextAsync(ToolCall.Replace("call-probe", "call-live", StringComparison.Ordinal), ct);
            var live = await host.ReadAsync(ct).FirstAsync(ct).AsTask().WaitAsync(StepTimeout, ct);
            Assert.IsInstanceOfType<RealtimeToolCallEvent>(live);
            Assert.AreEqual("call-live", ((RealtimeToolCallEvent)live).Call.CallId);

            using var gate = new WriteGate(host);
            await gate.BlockAudioAsync(host, ct);
            var captionCount = includeTool ? Capacity - 1 : Capacity;
            for (var i = 0; i < captionCount; i++)
            {
                if (includeTool && i == Capacity / 2)
                {
                    await upstream.SendTextAsync(ToolCall, ct);
                }

                await SendCaptionAsync(upstream, i, ct);
            }

            Assert.IsFalse(gate.Canceled.IsCompleted, "前 256 项不能触发饱和");
            await SendCaptionAsync(upstream, captionCount, ct);

            await AssertSaturationAsync(host, gate, captionCount, ct);
        });

    /// <summary>BT-04：取消已阻塞与仍排队的挂断，只结束调用方等待，不替宿主释放写门闩。</summary>
    [TestMethod]
    public Task HangUpAsync_BlockedAndQueued_PropagatesCallerCancellation() =>
        RunAsync(async (host, _, ct) =>
        {
            using var gate = new WriteGate(host);
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task writing = host.HangUpAsync(caller.Token);
            await gate.WaitForAsync(RealtimeFrameType.SessionClose, ct);
            Task queued = host.HangUpAsync(caller.Token);
            Assert.IsFalse(writing.IsCompleted);
            Assert.IsFalse(queued.IsCompleted);

            caller.Cancel();

            await Assert.ThrowsAsync<OperationCanceledException>(() => writing.WaitAsync(StopTimeout));
            await Assert.ThrowsAsync<OperationCanceledException>(() => queued.WaitAsync(StopTimeout));
            Assert.IsTrue(writing.IsCanceled && queued.IsCanceled, "挂断必须以取消态结束");
            Assert.IsFalse(gate.Canceled.IsCompleted, "调用方取消不能终止宿主写泵");
            Assert.AreEqual(1, gate.Attempts, "写门闩未放行前不能消费排队帧");
        });

    /// <summary>BT-05：先挂起读端，在交付 Closed 时取样，不能等挂断返回或事件流结束后再检查撤权。</summary>
    [TestMethod]
    public Task ReadAsync_NormalClosed_BusinessAlreadyRevokedAtDelivery() =>
        RunAsync(async (host, _, ct) =>
        {
            var revoked = host.BusinessRevoked;
            Assert.IsFalse(revoked.IsCancellationRequested, "正常挂断前不应撤权");
            var delivery = host.ReadAsync(ct)
                .Select(item => (Event: item, Revoked: revoked.IsCancellationRequested))
                .SingleAsync(ct).AsTask();

            await Task.WhenAll(delivery, host.HangUpAsync(ct)).WaitAsync(StepTimeout, ct);

            var (item, revokedAtDelivery) = await delivery;
            Assert.AreEqual(new RealtimeClosedEvent(SessionId, "completed"), item);
            Assert.IsTrue(revokedAtDelivery, "交付正常 Closed 时 BusinessRevoked 必须已经取消");
        });

    /// <summary>BT-06：第 257 项触发撤权，由回调首次释放宿主，释放不能反过来等待该回调返回。</summary>
    [TestMethod]
    public Task DisposeAsync_OverloadRevocationCallback_CanSynchronouslyWaitForFirstDispose() =>
        RunAsync(async (host, _, ct) =>
        {
            using var gate = new WriteGate(host);
            await gate.BlockAudioAsync(host, ct);
            await FillResultsAsync(host, Capacity, ct);
            Assert.IsFalse(host.BusinessRevoked.IsCancellationRequested, "第 256 项不应撤权");
            var child = ProviderProcess(host);
            Assert.IsNotNull(child);
            var callback = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = host.BusinessRevoked.Register(() =>
            {
                try
                {
                    // 仅在撤权后送 EOF；未确认自然退出时绝不调用可能强杀子进程的释放路径。
                    child.StandardInput.Close();
                    if (!child.WaitForExit((int)StepTimeout.TotalMilliseconds))
                    {
                        throw new TimeoutException("本机 Provider 收到 EOF 后未自然退出");
                    }

                    // 故意在回调内同步等待，保留超时结果，不能用回调退出后才完成的释放冒充成功。
                    callback.TrySetResult(host.DisposeAsync().AsTask().Wait(StopTimeout));
                }
                catch (Exception ex)
                {
                    callback.TrySetException(ex);
                }
            });

            try
            {
                var terminal = host.ReadAsync(ct).SingleAsync(ct).AsTask();
                Task overflow = Task.Run(() => SendResultAsync(host, Capacity, ct), ct);
                bool disposed = await callback.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                Assert.IsTrue(disposed, "撤权回调内首次 DisposeAsync 超时，释放不得等待回调自身结束");
                await Task.WhenAll(overflow, gate.Canceled, terminal).WaitAsync(StopTimeout, ct);
                Assert.IsTrue(await terminal is RealtimeFailedEvent { SessionId: SessionId, Code: "Overloaded", Fatal: true },
                    "撤权必须由控制队列过载触发，唯一终态应为本会话的致命 Overloaded");
            }
            finally
            {
                registration.Unregister(); // 外层超时时不能再同步等待回调退出。
            }
        }).WaitAsync(TimeSpan.FromSeconds(40)); // 兜底覆盖释放入口同步卡住及夹具清理（25 秒用例 + 10 秒自然退出）。

    private static async Task AssertSaturationAsync(
        RealtimeProviderProcessHost host, WriteGate gate, int captionCount, CancellationToken ct, params Task[] calls)
    {
        // WebSocket 发送完成不等于宿主入队。先等独立的写取消信号，再开放读端，绝不靠读出一项让出空位。
        var stopped = Task.WhenAll(calls.Append(gate.Canceled));
        try
        {
            await stopped.WaitAsync(StopTimeout, ct);
        }
        catch (TimeoutException)
        {
            // 仅在失败后读取当前积压取证；即使此时腾出槽位使宿主恢复，也必须判红。
            var states = string.Join(", ", calls.Select(task => task.Status));
            var eventsAtTimeout = await ReadToEndAsync(host, ct, $"写取消={gate.Canceled.IsCompleted}，调用状态=[{states}]");
            Assert.Fail($"第 257 项后未在 {StopTimeout} 内停止写入并结清等待；事后读到 {eventsAtTimeout.Count} 条");
        }

        var events = await ReadToEndAsync(host, ct);
        Assert.IsFalse(host.IsStarted, "饱和后会话必须失效");
        Assert.AreEqual(1, gate.Attempts, "失败后不可重放排队的控制帧或工具结果");
        Assert.IsFalse(events.Any(e => e is RealtimeClosedEvent), "本地饱和不能伪造 Closed，包括 EOF 兜底");
        Assert.IsFalse(events.Any(e => e is RealtimeToolCallEvent), "失效后未消费的工具不得交给上层执行");
        Assert.HasCount(captionCount + 1, events, "已接纳字幕之后只能有唯一的 Failed");
        for (var i = 0; i < captionCount; i++)
        {
            Assert.IsInstanceOfType<RealtimeCaptionEvent>(events[i], $"第 {i} 条必须是已接纳字幕");
            var item = (RealtimeCaptionEvent)events[i];
            Assert.AreEqual(SessionId, item.SessionId);
            Assert.IsTrue(item.Caption.IsFinal);
            Assert.AreEqual($"final-{i}", item.Caption.Text, "终稿不得覆盖、重复或乱序");
        }

        Assert.IsInstanceOfType<RealtimeFailedEvent>(events[^1]);
        var failure = (RealtimeFailedEvent)events[^1];
        Assert.AreEqual(SessionId, failure.SessionId);
        Assert.IsTrue(failure.Fatal, "饱和必须是不可恢复的失败");
        Assert.IsFalse(string.IsNullOrWhiteSpace(failure.Code), "内部失败须提供错误码");
    }

    private static async Task<List<RealtimeEvent>> ReadToEndAsync(
        RealtimeProviderProcessHost host, CancellationToken ct, string context = "")
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(StopTimeout);
        var events = new List<RealtimeEvent>();
        try
        {
            await foreach (var item in host.ReadAsync(deadline.Token))
            {
                events.Add(item);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            Assert.Fail($"{context} 事件流未结束：Caption={events.OfType<RealtimeCaptionEvent>().Count()}，" +
                $"ToolCall={events.OfType<RealtimeToolCallEvent>().Count()}，Failed={events.OfType<RealtimeFailedEvent>().Count()}，" +
                $"Closed={events.OfType<RealtimeClosedEvent>().Count()}");
        }

        return events;
    }

    private static Task SendCaptionAsync(FakeUpstreamServer upstream, int i, CancellationToken ct) =>
        upstream.SendTextAsync(
            $$"""{"type":"response.audio_transcript.done","response_id":"resp-{{i}}","item_id":"item-{{i}}","transcript":"final-{{i}}"}""", ct);

    private static Task SendResultAsync(RealtimeProviderProcessHost host, int i, CancellationToken ct) =>
        host.SendToolResultAsync(new AssistantToolResult(SessionId, "r00000001", $"call-{i}", true, "{}", null), ct);

    private static async Task FillResultsAsync(RealtimeProviderProcessHost host, int count, CancellationToken ct)
    {
        for (var i = 0; i < count; i++)
        {
            await SendResultAsync(host, i, ct).WaitAsync(StopTimeout, ct);
        }
    }

    private static async Task RunAsync(Func<RealtimeProviderProcessHost, FakeUpstreamServer, CancellationToken, Task> test)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        await using var fixture = await FakeRealtimeProviderFixture.StartAsync(ct);
        Assert.AreEqual("127.0.0.1", new Uri(fixture.UpstreamEndpoint).Host);
        var factory = new RealtimeProviderProcessHost.Factory(fixture.Registry, fixture.ConfigStore);
        var host = (RealtimeProviderProcessHost)factory.Create(SessionId, fixture.ProviderId);
        try
        {
            var options = new RealtimeSessionOptions(fixture.ProviderId, "qwen-realtime-test", "Cherry",
                [new RealtimeToolDescriptor("probe", "测试探针", """{"type":"object"}""")], TimeSpan.FromSeconds(6))
            {
                OutputEnabled = false,
            };
            var upstream = fixture.Upstream;
            Task start = host.StartAsync(options, ct);
            await upstream.AcceptAsync(ct).WaitAsync(StepTimeout, ct);
            await upstream.SendTextAsync("""{"type":"session.created","session":{"id":"bt"}}""", ct);
            using var update = JsonDocument.Parse(await upstream.ReceiveTextAsync(ct).WaitAsync(StepTimeout, ct));
            Assert.AreEqual("session.update", update.RootElement.GetProperty("type").GetString());
            await upstream.SendTextAsync("""{"type":"session.updated","session":{}}""", ct);
            await start.WaitAsync(StepTimeout, ct);

            await test(host, upstream, ct);
        }
        finally
        {
            await timeout.CancelAsync();
            // serve 收到 SessionClose 后仍会等待下一会话；先给 stdin EOF，确认自然退出后才允许宿主释放。
            if (ProviderProcess(host) is { HasExited: false } child)
            {
                child.StandardInput.Close();
                using var exit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await child.WaitForExitAsync(exit.Token);
            }

            await host.DisposeAsync();
        }
    }

    // 宿主没有单独关闭 stdin 的入口；仅清理访问进程，不探测或改写私有队列。
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "process")]
    private static extern ref Process? ProviderProcess(RealtimeProviderProcessHost host);

    private sealed class WriteGate : IDisposable
    {
        private readonly TaskCompletionSource<byte> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int attempts;

        public WriteGate(RealtimeProviderProcessHost host) => host.FrameWriteOverride = WriteAsync;

        public int Attempts => Volatile.Read(ref attempts);
        public Task Canceled => canceled.Task;

        public async Task BlockAudioAsync(RealtimeProviderProcessHost host, CancellationToken ct)
        {
            host.PushInput(new float[RealtimeFrameType.InputPcmBytes / 2], 16000);
            await WaitForAsync(RealtimeFrameType.InputAudio, ct);
        }

        public async Task WaitForAsync(byte expected, CancellationToken ct)
        {
            Assert.AreEqual(expected, await entered.Task.WaitAsync(StepTimeout, ct), "必须卡在指定帧的实际写入处");
        }

        private async Task WriteAsync(byte[] frame, CancellationToken ct)
        {
            Interlocked.Increment(ref attempts);
            entered.TrySetResult(frame[0]);
            try
            {
                await release.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                canceled.TrySetResult();
                throw;
            }
        }

        public void Release() => release.TrySetResult();
        public void Dispose() => Release();
    }
}
