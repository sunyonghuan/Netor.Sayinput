using Netor.Sayinput.Application.Audio;
using Netor.Sayinput.Application.Tests.Services;

namespace Netor.Sayinput.Application.Tests.Audio;

/// <summary>
/// <see cref="AssistantUplinkPump"/> 单元测试（9 用例）：
/// 用 <see cref="FakeRealtimeSession"/> 验证未绑定丢弃、帧送达、队满丢最旧背压、Detach 停送、
/// 重复 Attach 旧帧不串会话、重复 Attach 旧 Push 在途有界完成、DisposeAsync 幂等且不释放会话、
/// Accept 拷贝隔离与外部取消停送；
/// 不做真实音频采集与网络。
/// </summary>
[TestClass]
public sealed class AssistantUplinkPumpTests
{
    /// <summary>20ms 轮询等待条件成立；超过 timeoutMs 仍未成立则断言失败。</summary>
    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 2000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                Assert.Fail("等待条件超时");
            }

            await Task.Delay(20);
        }
    }

    /// <summary>未 Attach 时 Accept 直接丢弃不拷贝：不抛错、不计入队满丢弃数。</summary>
    [TestMethod]
    public async Task Accept_未Attach_丢弃不抛错()
    {
        var pump = new AssistantUplinkPump();
        try
        {
            // 未绑定会话：回调路径静默丢弃，DroppedCount 只统计队满丢弃，应保持 0。
            for (var i = 0; i < 3; i++)
            {
                pump.Accept(new float[] { 1f, 2f }, 16000);
            }

            Assert.AreEqual(0L, pump.DroppedCount);
        }
        finally
        {
            await pump.DisposeAsync();
        }
    }

    /// <summary>Attach 后帧经后台发送循环送达会话：样本内容与采样率原样透传。</summary>
    [TestMethod]
    public async Task Attach后_帧送达()
    {
        var fake = new FakeRealtimeSession();
        var pump = new AssistantUplinkPump();
        try
        {
            await pump.Attach(fake);
            pump.Accept(new float[] { 0.1f, 0.2f, 0.3f }, 16000);

            await WaitUntil(() => fake.PushCount >= 1);

            CollectionAssert.AreEqual(new float[] { 0.1f, 0.2f, 0.3f }, fake.LastSamples);
            Assert.AreEqual(16000, fake.LastSampleRate);
        }
        finally
        {
            await pump.DisposeAsync();
        }
    }

    /// <summary>队满丢最旧且计数（协议 §5 背压）：消费被闸门卡住时写满容量 4 后丢最旧，恢复后送达最新帧。</summary>
    [TestMethod]
    public async Task 队满丢最旧且计数()
    {
        var gate = new ManualResetEventSlim(false);
        var fake = new FakeRealtimeSession { PushBehavior = () => gate.Wait(5000) };
        var pump = new AssistantUplinkPump(capacity: 4);
        try
        {
            await pump.Attach(fake);

            // 首帧被发送循环取走并卡在 PushBehavior 闸门内，队列此刻为空。
            pump.Accept(new float[] { 99f }, 16000);
            await WaitUntil(() => fake.PushCount >= 1);
            // 再写 6 帧：首帧已被取走卡在闸门，队列为空；容量 4 写满后丢最旧，恰好丢弃 2 帧（6-4）。
            for (var i = 1; i <= 6; i++)
            {
                pump.Accept(new float[] { (float)i }, 16000);
            }

            Assert.AreEqual(2L, pump.DroppedCount);

            // 放行闸门：队列剩余的较新帧陆续送达，最后一帧应为 6。
            gate.Set();
            await WaitUntil(() => fake.PushCount >= 5);
            Assert.AreEqual(6f, fake.LastSamples![0]);
        }
        finally
        {
            gate.Set();
            gate.Dispose();
            await pump.DisposeAsync();
        }
    }

    /// <summary>Detach 后 Accept 立即丢弃：会话不再收到任何新帧。</summary>
    [TestMethod]
    public async Task Detach后_不再送达()
    {
        var fake = new FakeRealtimeSession();
        var pump = new AssistantUplinkPump();
        try
        {
            await pump.Attach(fake);
            pump.Accept(new float[] { 1f }, 16000);
            await WaitUntil(() => fake.PushCount >= 1);

            await pump.Detach();
            var snapshot = fake.PushCount;

            // 解绑后再写 3 帧：应全部静默丢弃，PushCount 保持不变。
            for (var i = 0; i < 3; i++)
            {
                pump.Accept(new float[] { (float)i }, 16000);
            }

            await Task.Delay(150);
            Assert.AreEqual(snapshot, fake.PushCount);
        }
        finally
        {
            await pump.DisposeAsync();
        }
    }

    /// <summary>重复 Attach 先 Detach 旧绑定并清队列：旧会话残留帧不得串入新会话，旧会话不再收到新帧。</summary>
    [TestMethod]
    public async Task 重复Attach_旧帧不串会话()
    {
        var gate1 = new ManualResetEventSlim(false);
        var fake1 = new FakeRealtimeSession { PushBehavior = () => gate1.Wait(5000) };
        var fake2 = new FakeRealtimeSession();
        var pump = new AssistantUplinkPump();
        try
        {
            await pump.Attach(fake1);

            // 首帧被发送循环取走并卡在闸门内，消费者暂停。
            pump.Accept(new float[] { 99f }, 16000);
            await WaitUntil(() => fake1.PushCount >= 1);

            // 再写 2 帧旧值留在队列，作为 Attach 应清掉的残留。
            pump.Accept(new float[] { 10f }, 16000);
            pump.Accept(new float[] { 11f }, 16000);

            gate1.Set();
            await pump.Attach(fake2);
            pump.Accept(new float[] { 42f }, 16000);

            // 新会话首帧必须是新值 42，而非旧队列残留 10/11。
            await WaitUntil(() => fake2.PushCount >= 1);
            Assert.AreEqual(42f, fake2.LastSamples![0]);

            // 旧会话在换绑后不再收到任何帧。
            var s1 = fake1.PushCount;
            await Task.Delay(150);
            Assert.AreEqual(s1, fake1.PushCount);
        }
        finally
        {
            gate1.Set();
            gate1.Dispose();
            await pump.DisposeAsync();
        }
    }

    /// <summary>
    /// 重复 Attach 时旧 Push 仍在途：旧发送循环卡在 PushBehavior 闸门内无法响应取消，
    /// 生产 Detach 用 Task.WhenAny(loop, 2 秒) 超时保护，超时只记警告放弃等待，
    /// 故 Attach 应在有界时间（2s + 余量，共 5s）内完成而非悬挂；换绑后新帧正常送达，
    /// 放行闸门后旧循环因 CTS 已取消直接退出，旧会话不再收到任何帧。
    /// </summary>
    [TestMethod]
    public async Task 重复Attach_旧Push在途_有界完成且旧会话不再收帧()
    {
        // 闸门等待上限 10s：须覆盖 Detach 的 2s 超时窗口，确保 Attach 返回前旧循环始终阻塞在 Push 内。
        var gate1 = new ManualResetEventSlim(false);
        var fake1 = new FakeRealtimeSession { PushBehavior = () => gate1.Wait(10000) };
        var fake2 = new FakeRealtimeSession();
        var pump = new AssistantUplinkPump();
        try
        {
            await pump.Attach(fake1);

            // 首帧被发送循环取走并卡在 PushBehavior 内（PushCount 在钩子前递增），旧循环在途。
            pump.Accept(new float[] { 99f }, 16000);
            await WaitUntil(() => fake1.PushCount >= 1);

            // 不放行闸门直接 Attach：Detach 等旧循环 2s 超时后放弃等待，Attach 应有界完成不悬挂。
            var attachTask = pump.Attach(fake2);
            var winner = await Task.WhenAny(attachTask, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.AreSame(attachTask, winner, "Attach 未在 Detach 2s 超时 + 余量（共 5s）内完成，疑似悬挂。");
            await attachTask;

            // 换绑后新帧正常送达新会话。
            pump.Accept(new float[] { 42f }, 16000);
            await WaitUntil(() => fake2.PushCount >= 1);
            Assert.AreEqual(42f, fake2.LastSamples![0]);

            // 放行闸门：旧 Push 返回后循环条件检测到 CTS 已取消直接退出，不再消费任何帧。
            var s1 = fake1.PushCount;
            gate1.Set();
            await Task.Delay(150);
            Assert.AreEqual(s1, fake1.PushCount);
        }
        finally
        {
            gate1.Set();
            gate1.Dispose();
            await pump.DisposeAsync();
        }
    }

    /// <summary>DisposeAsync 幂等：重复调用不抛错，且不负责 Dispose 会话（会话生命周期归绑定方）。</summary>
    [TestMethod]
    public async Task DisposeAsync幂等_不释放会话()
    {
        var fake = new FakeRealtimeSession();
        var pump = new AssistantUplinkPump();
        try
        {
            await pump.Attach(fake);

            await pump.DisposeAsync();
            await pump.DisposeAsync();

            Assert.AreEqual(0, fake.DisposeCount);
        }
        finally
        {
            await pump.DisposeAsync();
        }
    }

    /// <summary>Accept 拷贝隔离：入队后立即改写调用方缓冲区，不影响已入队样本（回调缓冲区会复用）。</summary>
    [TestMethod]
    public async Task Accept拷贝隔离()
    {
        var fake = new FakeRealtimeSession();
        var pump = new AssistantUplinkPump();
        try
        {
            await pump.Attach(fake);

            var buf = new float[] { 1f, 2f, 3f };
            pump.Accept(buf, 16000);
            buf[0] = 9f;
            buf[1] = 9f;
            buf[2] = 9f;

            await WaitUntil(() => fake.PushCount >= 1);

            CollectionAssert.AreEqual(new float[] { 1f, 2f, 3f }, fake.LastSamples);
        }
        finally
        {
            await pump.DisposeAsync();
        }
    }

    /// <summary>外部取消等同 Detach：取消令牌后发送循环退出，后续 Accept 不再送达会话。</summary>
    [TestMethod]
    public async Task 外部取消_停止送达()
    {
        var cts = new CancellationTokenSource();
        var fake = new FakeRealtimeSession();
        var pump = new AssistantUplinkPump();
        try
        {
            await pump.Attach(fake, cts.Token);
            pump.Accept(new float[] { 1f }, 16000);
            await WaitUntil(() => fake.PushCount >= 1);

            cts.Cancel();
            await Task.Delay(150);
            var snapshot = fake.PushCount;

            // 取消后再写 3 帧：发送循环已退出，PushCount 保持不变。
            for (var i = 0; i < 3; i++)
            {
                pump.Accept(new float[] { (float)i }, 16000);
            }

            await Task.Delay(150);
            Assert.AreEqual(snapshot, fake.PushCount);
        }
        finally
        {
            cts.Dispose();
            await pump.DisposeAsync();
        }
    }
}