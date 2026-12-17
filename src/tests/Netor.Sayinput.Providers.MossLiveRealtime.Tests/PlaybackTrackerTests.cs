using Netor.Sayinput.Providers.MossLiveRealtime;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

/// <summary>
/// PlaybackTracker（播放回执跟踪器）的纯逻辑单元测试（8b-ack 定稿 §7）：
/// chunk 全部字节播完才回执、completed 至多一次、零 chunk 立即 completed、
/// 打断兜底回执与 played_audio_ms 计算、旧代次忽略、Reset 清状态。
/// 回调用 List 收集同步 Task.CompletedTask，不依赖音频设备与网络。
/// </summary>
[TestClass]
public sealed class PlaybackTrackerTests
{
    private const string Run = "run-1";
    private const string Turn = "turn-1";

    /// <summary>同一帧已记完两个 chunk，在第一条回调内暂停，允许另一线程提交 audio.done。</summary>
    [TestMethod]
    public async Task Publish_ConcurrentDone_CannotOvertakeSecondChunk()
    {
        var events = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(10);
        var tracker = new PlaybackTracker();
        tracker.OnChunkEnqueued(Run, Turn, 1, 480);
        tracker.OnChunkEnqueued(Run, Turn, 2, 480);
        tracker.SendChunkCompleted = (_, _, id) =>
        {
            events.Enqueue($"chunk:{id}");
            if (id == 1)
            {
                entered.SetResult();
                Assert.IsTrue(release.Wait(timeout));
            }
            return Task.CompletedTask;
        };
        tracker.SendCompleted = (_, _) =>
        {
            events.Enqueue("completed");
            return Task.CompletedTask;
        };

        var play = Task.Run(() => tracker.OnFramePlayed(0, Run, Turn, [(1, 480), (2, 480)], 960));
        try
        {
            await entered.Task.WaitAsync(timeout);
            await Task.Run(() => tracker.OnAudioDone(Run, Turn)).WaitAsync(timeout);
        }
        finally
        {
            release.Set();
            await play.WaitAsync(timeout);
        }

        Assert.AreEqual("chunk:1,chunk:2,completed", string.Join(",", events));
    }

    /// <summary>重入登记的 completed 排在本帧之后；异常可见且不阻断本批或下一批。</summary>
    [TestMethod]
    public void Publish_ReentrantDoneAndThrow_DrainsAndReleasesDispatcher()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 480);
        tracker.OnChunkEnqueued(Run, Turn, 2, 480);
        var callbackError = new InvalidOperationException("callback");
        var firstAck = true;
        tracker.SendChunkCompleted = (_, _, id) =>
        {
            events.Add($"chunk:{id}");
            if (firstAck && id == 1)
            {
                firstAck = false;
                tracker.OnAudioDone(Run, Turn);
                throw callbackError;
            }
            return Task.CompletedTask;
        };

        var thrown = Assert.ThrowsExactly<InvalidOperationException>(() =>
            tracker.OnFramePlayed(0, Run, Turn, [(1, 480), (2, 480)], 960));
        Assert.AreSame(callbackError, thrown);
        Assert.AreEqual($"chunk:1,chunk:2,completed:{Run}:{Turn}", string.Join(",", events));
        tracker.OnAudioDone(Run, "next");
        Assert.AreEqual($"chunk:1,chunk:2,completed:{Run}:{Turn},completed:{Run}:next", string.Join(",", events));
    }

    /// <summary>创建跟踪器并把三类回执按触发顺序记入 events（同步完成）。</summary>
    private static PlaybackTracker CreateTracker(List<string> events)
    {
        var tracker = new PlaybackTracker();
        tracker.SendChunkCompleted = (runId, turnId, chunkId) =>
        {
            events.Add($"chunk:{runId}:{turnId}:{chunkId}");
            return Task.CompletedTask;
        };
        tracker.SendCompleted = (runId, turnId) =>
        {
            events.Add($"completed:{runId}:{turnId}");
            return Task.CompletedTask;
        };
        tracker.SendStopped = (runId, turnId, ms, reason) =>
        {
            events.Add($"stopped:{runId}:{turnId}:{ms}:{reason}");
            return Task.CompletedTask;
        };
        return tracker;
    }

    /// <summary>部分字节播完不回执：登记 960 字节只播 480，不发 chunk.completed。</summary>
    [TestMethod]
    public void OnBytesPlayed_PartialBytes_DoesNotAckChunk()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, chunkId: 1, pcm24Bytes: 960);

        tracker.OnBytesPlayed(0, Run, Turn, 1, bytes: 480);

        Assert.AreEqual(0, events.Count);
    }

    /// <summary>全部字节播完才回执且每 chunk 至多一次：分两次播满 960 回执一次，多播不重复。</summary>
    [TestMethod]
    public void OnBytesPlayed_AllBytes_AcksChunkExactlyOnce()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 960);

        tracker.OnBytesPlayed(0, Run, Turn, 1, 480);
        tracker.OnBytesPlayed(0, Run, Turn, 1, 480);
        tracker.OnBytesPlayed(0, Run, Turn, 1, 480); // 超出登记字节，防御性不重复回执。

        CollectionAssert.AreEqual(new[] { $"chunk:{Run}:{Turn}:1" }, events);
    }

    /// <summary>同 chunkId 重复登记按字节累加：480+480 登记后播 480 不回执，播满 960 才回执。</summary>
    [TestMethod]
    public void OnChunkEnqueued_DuplicateRegistration_AccumulatesBytes()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 480);
        tracker.OnChunkEnqueued(Run, Turn, 1, 480);

        tracker.OnBytesPlayed(0, Run, Turn, 1, 480);
        Assert.AreEqual(0, events.Count);

        tracker.OnBytesPlayed(0, Run, Turn, 1, 480);
        CollectionAssert.AreEqual(new[] { $"chunk:{Run}:{Turn}:1" }, events);
    }

    /// <summary>播放先完成、audio.done 后到：done 时全部已回执 → 立即 completed。</summary>
    [TestMethod]
    public void OnAudioDone_AfterAllPlayed_SendsCompleted()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 960);
        tracker.OnBytesPlayed(0, Run, Turn, 1, 960);

        tracker.OnAudioDone(Run, Turn);

        CollectionAssert.AreEqual(
            new[] { $"chunk:{Run}:{Turn}:1", $"completed:{Run}:{Turn}" }, events);
    }

    /// <summary>done 先到、播放后完成：completed 只在播满时发一次，后续再播不重复。</summary>
    [TestMethod]
    public void OnAudioDone_DoneFirst_CompletedSentOnlyOnce()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 960);

        tracker.OnAudioDone(Run, Turn); // 尚有未播 chunk，不 completed。
        Assert.AreEqual(0, events.Count);

        tracker.OnBytesPlayed(0, Run, Turn, 1, 960);
        tracker.OnBytesPlayed(0, Run, Turn, 1, 480); // 再播不重复。
        tracker.OnAudioDone(Run, Turn); // 重复 done 不重复。

        CollectionAssert.AreEqual(
            new[] { $"chunk:{Run}:{Turn}:1", $"completed:{Run}:{Turn}" }, events);
    }

    /// <summary>零 chunk 且 audio.done → 立即 completed。</summary>
    [TestMethod]
    public void OnAudioDone_ZeroChunks_SendsCompletedImmediately()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);

        tracker.OnAudioDone(Run, Turn);

        CollectionAssert.AreEqual(new[] { $"completed:{Run}:{Turn}" }, events);
    }

    /// <summary>
    /// 打断：已播完 chunk 的回执在前，队首未完成 chunk 的 played_audio_ms 只算其已播字节。
    /// chunk1 播满 960（回执），chunk2 播 240/960 → ms=240/48=5；drained 未播 720 字节不计。
    /// </summary>
    [TestMethod]
    public void OnInterrupted_PartialHeadChunk_ReportsPlayedMsOnly()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 960);
        tracker.OnChunkEnqueued(Run, Turn, 2, 960);
        tracker.OnBytesPlayed(0, Run, Turn, 1, 960);
        tracker.OnBytesPlayed(0, Run, Turn, 2, 240);

        tracker.AdvanceGeneration();
        tracker.OnInterrupted(
            new List<(string RunId, string TurnId, long ChunkId, int Bytes)> { (Run, Turn, 2, 720) },
            reason: "upstreamInterrupted");

        CollectionAssert.AreEqual(
            new[] { $"chunk:{Run}:{Turn}:1", $"stopped:{Run}:{Turn}:5:upstreamInterrupted" }, events);
    }

    /// <summary>打断：队首未完成 chunk 未开始播放 → played_audio_ms=0。</summary>
    [TestMethod]
    public void OnInterrupted_HeadNotStarted_ReportsZeroMs()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 960);

        tracker.AdvanceGeneration();
        tracker.OnInterrupted(
            new List<(string RunId, string TurnId, long ChunkId, int Bytes)> { (Run, Turn, 1, 960) },
            reason: "explicitCancel");

        CollectionAssert.AreEqual(new[] { $"stopped:{Run}:{Turn}:0:explicitCancel" }, events);
    }

    /// <summary>打断：未播队列字节不计入 ms。chunk1 播 480/960（ms=10），drained 含 chunk1 残余与整段 chunk2。</summary>
    [TestMethod]
    public void OnInterrupted_UnplayedQueueBytes_NotCountedInMs()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 960);
        tracker.OnChunkEnqueued(Run, Turn, 2, 960);
        tracker.OnBytesPlayed(0, Run, Turn, 1, 480);

        tracker.AdvanceGeneration();
        tracker.OnInterrupted(
            new List<(string RunId, string TurnId, long ChunkId, int Bytes)>
            {
                (Run, Turn, 1, 480),
                (Run, Turn, 2, 960),
            },
            reason: "upstreamInterrupted");

        // ms 只取队首 chunk1 的已播 480/48=10；chunk2 未播不回执也不计 ms。
        CollectionAssert.AreEqual(new[] { $"stopped:{Run}:{Turn}:10:upstreamInterrupted" }, events);
    }

    /// <summary>
    /// 打断兜底：已播完（零字节登记视为播满）但未回执的 chunk 先补发 chunk.completed，
    /// 再对队首未完成 chunk 发 stopped，顺序为先 chunk 后 stopped。
    /// </summary>
    [TestMethod]
    public void OnInterrupted_FullyPlayedUnackedChunk_AckedBeforeStopped()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, pcm24Bytes: 0); // 零字节：播满但从未触发 OnBytesPlayed。
        tracker.OnChunkEnqueued(Run, Turn, 2, 960);
        tracker.OnBytesPlayed(0, Run, Turn, 2, 240);

        tracker.AdvanceGeneration();
        tracker.OnInterrupted(
            new List<(string RunId, string TurnId, long ChunkId, int Bytes)> { (Run, Turn, 2, 720) },
            reason: "upstreamInterrupted");

        CollectionAssert.AreEqual(
            new[] { $"chunk:{Run}:{Turn}:1", $"stopped:{Run}:{Turn}:5:upstreamInterrupted" }, events);
    }

    /// <summary>打断：无进行中（已登记未回执）chunk 时不发 stopped；drained 为空同样不发。</summary>
    [TestMethod]
    public void OnInterrupted_NoInProgressChunk_DoesNotSendStopped()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 960);
        tracker.OnBytesPlayed(0, Run, Turn, 1, 960); // 已回执，无进行中。
        events.Clear();

        tracker.AdvanceGeneration();
        tracker.OnInterrupted(
            new List<(string RunId, string TurnId, long ChunkId, int Bytes)>(),
            reason: "upstreamInterrupted");

        Assert.AreEqual(0, events.Count);
    }

    /// <summary>打断：队首查找仅限 drained 中出现的 (run,turn)；未被打断的回合不发 stopped。</summary>
    [TestMethod]
    public void OnInterrupted_HeadSelection_LimitedToDrainedTurns()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 960); // 回合 A 进行中，但不在 drained 中。
        tracker.OnChunkEnqueued(Run, "turn-2", 1, 960);
        tracker.OnBytesPlayed(0, Run, "turn-2", 1, 96);

        tracker.AdvanceGeneration();
        tracker.OnInterrupted(
            new List<(string RunId, string TurnId, long ChunkId, int Bytes)> { (Run, "turn-2", 1, 864) },
            reason: "explicitCancel");

        CollectionAssert.AreEqual(new[] { $"stopped:{Run}:turn-2:2:explicitCancel" }, events);
    }

    /// <summary>旧代次 OnBytesPlayed 忽略：AdvanceGeneration 后旧代次播满不回执，新代次正常。</summary>
    [TestMethod]
    public void OnBytesPlayed_StaleGeneration_Ignored()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 960);

        tracker.AdvanceGeneration(); // 代次 0 → 1。
        Assert.AreEqual(1L, tracker.CurrentGeneration);

        tracker.OnBytesPlayed(generation: 0, Run, Turn, 1, bytes: 960); // 旧代次残帧，忽略。
        Assert.AreEqual(0, events.Count);

        tracker.OnBytesPlayed(generation: 1, Run, Turn, 1, bytes: 960);
        CollectionAssert.AreEqual(new[] { $"chunk:{Run}:{Turn}:1" }, events);
    }

    /// <summary>Reset 清全部登记与计数但代次不归零：旧归属播放被忽略，旧回合 done 视为零 chunk 立即 completed。</summary>
    [TestMethod]
    public void Reset_ClearsState_KeepsGenerationMonotonic()
    {
        var events = new List<string>();
        var tracker = CreateTracker(events);
        tracker.OnChunkEnqueued(Run, Turn, 1, 960);
        tracker.OnBytesPlayed(0, Run, Turn, 1, 480);
        tracker.AdvanceGeneration();

        tracker.Reset();
        Assert.AreEqual(1L, tracker.CurrentGeneration); // 代次单调，不归零。

        tracker.OnBytesPlayed(1, Run, Turn, 1, 480); // 登记已清，忽略。
        Assert.AreEqual(0, events.Count);

        tracker.OnAudioDone(Run, Turn); // 状态已清：零 chunk + done → 立即 completed。
        CollectionAssert.AreEqual(new[] { $"completed:{Run}:{Turn}" }, events);
    }

    /// <summary>回调为 null 时跳过不抛异常：全部状态流转正常执行。</summary>
    [TestMethod]
    public void NullCallbacks_SkippedWithoutThrow()
    {
        var tracker = new PlaybackTracker(); // 三个回调均为 null。
        tracker.OnChunkEnqueued(Run, Turn, 1, 960);
        tracker.OnBytesPlayed(0, Run, Turn, 1, 960);
        tracker.OnAudioDone(Run, Turn);
        tracker.AdvanceGeneration();
        tracker.OnInterrupted(
            new List<(string RunId, string TurnId, long ChunkId, int Bytes)>(),
            reason: "upstreamInterrupted");
        tracker.Reset();
    }
}