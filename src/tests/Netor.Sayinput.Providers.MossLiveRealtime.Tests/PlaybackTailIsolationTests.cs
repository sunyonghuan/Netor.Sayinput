using System.Runtime.CompilerServices;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

[TestClass]
public sealed class PlaybackTailIsolationTests
{
    /// <summary>A 的尾帧应单独排空，B 不能仅消费 560/960 字节就收到完成回执。</summary>
    [TestMethod]
    public async Task AudioDone_AdjacentTurns_IsolatesTailAndReceipts()
    {
        await using var writer = new RealtimeFrameWriter(Stream.Null);
        var session = CreateSession(writer);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var events = new List<string>();
        using var sink = new RecordingSink(events, stop);
        Sink(session) = sink;
        var tracker = Tracker(session);
        tracker.SendChunkCompleted = (run, turn, chunk) =>
        {
            events.Add($"ack={run}/{turn}/{chunk}");
            return Task.CompletedTask;
        };
        tracker.SendCompleted = (run, turn) =>
        {
            events.Add($"done={run}/{turn}");
            return Task.CompletedTask;
        };

        Enqueue(session, Enumerable.Repeat((byte)1, 400).ToArray(), "r", "A", 1);
        tracker.OnAudioDone("r", "A");
        Enqueue(session, Enumerable.Repeat((byte)2, 960).ToArray(), "r", "B", 2);
        tracker.OnAudioDone("r", "B");
        await PlayAsync(session, stop.Token);

        Assert.AreEqual("A400+B0 ack=r/A/1 done=r/A A0+B960 ack=r/B/2 done=r/B",
            string.Join(" ", events));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(398)]
    [DataRow(400)]
    [DataRow(560)]
    [DataRow(960)]
    public async Task AudioDone_PaddedTail_CreditsOnlyWrittenValidBytes(int written)
    {
        await using var writer = new RealtimeFrameWriter(Stream.Null);
        var session = CreateSession(writer);
        ResetPlayback(session);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var events = new List<string>();
        using var sink = new RecordingSink(events, stop, tailWrite: written);
        Sink(session) = sink;
        var tracker = Tracker(session);
        tracker.SendChunkCompleted = (run, turn, id) =>
        {
            events.Add($"ack={run}/{turn}/{id}");
            return Task.CompletedTask;
        };
        tracker.SendCompleted = (run, turn) =>
        {
            events.Add($"done={run}/{turn}");
            return Task.CompletedTask;
        };

        Enqueue(session, Enumerable.Repeat((byte)1, 400).ToArray(), "r", "A", 1);
        tracker.OnAudioDone("r", "A");
        var queue = Queue(session);
        Assert.AreEqual(1, queue.Count);
        Assert.IsTrue(queue.TryDequeue(out var frame));
        Assert.AreEqual(400, frame.Payload.ValidBytes);
        queue.Enqueue(frame.Payload);
        await PlayAsync(session, stop.Token);

        Assert.AreEqual((long)Math.Min(written, 400), ReadPlayedBytes(tracker));
        Assert.AreEqual(written >= 400 ? "A400+B0 ack=r/A/1 done=r/A" : "A400+B0",
            string.Join(" ", events));
    }

    // 回执只能证明越过阈值，不能区分精确短写或多记补零。播放循环退出后读取私有计数。
    private static long ReadPlayedBytes(PlaybackTracker tracker)
    {
        var field = typeof(PlaybackTracker).GetField("_turns",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var turns = (System.Collections.IDictionary)field!.GetValue(tracker)!;
        var turn = turns[("r", "A")]!;
        var chunks = (System.Collections.IDictionary)turn.GetType().GetProperty("ById")!.GetValue(turn)!;
        var chunk = chunks[1L]!;
        return (long)chunk.GetType().GetProperty("PlayedBytes")!.GetValue(chunk)!;
    }

    [TestMethod]
    [DataRow(398, "A400+B560 A0+B400")]
    [DataRow(560, "A400+B560 ack=7 A0+B400")]
    [DataRow(960, "A400+B560 ack=7 A0+B400 ack=9 done")]
    public async Task AudioDone_ChunkBoundary_CreditsOnlyWrittenPrefix(int firstWrite, string expected)
    {
        await using var writer = new RealtimeFrameWriter(Stream.Null);
        var session = CreateSession(writer);
        ResetPlayback(session);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var events = new List<string>();
        using var sink = new RecordingSink(events, stop, firstWrite);
        Sink(session) = sink;
        var tracker = Tracker(session);
        tracker.SendChunkCompleted = (_, _, id) =>
        {
            events.Add($"ack={id}");
            return Task.CompletedTask;
        };
        tracker.SendCompleted = (_, _) =>
        {
            events.Add("done");
            return Task.CompletedTask;
        };

        Enqueue(session, Enumerable.Repeat((byte)1, 400).ToArray(), "r", "A", 7);
        Enqueue(session, Enumerable.Repeat((byte)2, 960).ToArray(), "r", "A", 9);
        tracker.OnAudioDone("r", "A");
        tracker.OnAudioDone("r", "A");
        Assert.AreEqual(2, Queue(session).Count);
        await PlayAsync(session, stop.Token);
        Assert.AreEqual(expected, string.Join(" ", events));
    }

    [TestMethod]
    public async Task AudioDone_InterleavedTurns_QueuesOnlyMatchingTailImmediately()
    {
        await using var writer = new RealtimeFrameWriter(Stream.Null);
        var session = CreateSession(writer);
        using var stop = new CancellationTokenSource();
        using var sink = new RecordingSink([], stop);
        Sink(session) = sink;
        Enqueue(session, Enumerable.Repeat((byte)1, 400).ToArray(), "r", "A", 1);
        Enqueue(session, Enumerable.Repeat((byte)2, 600).ToArray(), "r", "B", 2);
        Assert.AreEqual(0, Queue(session).Count);
        Tracker(session).OnAudioDone("r", "A");
        Assert.AreEqual(1, Queue(session).Count);
        Assert.IsTrue(Queue(session).TryDequeue(out var frame));
        Assert.AreEqual(400, frame.Payload.ValidBytes);
        Assert.AreEqual(960, frame.Payload.Pcm.Length);
        Assert.IsTrue(frame.Payload.Pcm.AsSpan(0, 400).IndexOfAnyExcept((byte)1) < 0);
        Assert.IsTrue(frame.Payload.Pcm.AsSpan(400).IndexOfAnyExcept((byte)0) < 0);
    }

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(560, false)]
    [DataRow(958, false)]
    [DataRow(960, false)]
    [DataRow(960, true)]
    public async Task AudioDone_IndependentTurns_RequiresFullWrite(int acceptedB, bool lateA)
    {
        await using var writer = new RealtimeFrameWriter(Stream.Null);
        var session = CreateSession(writer);
        ResetPlayback(session);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var events = new List<string>();
        using var sink = new RecordingSink(events, stop, acceptedB: acceptedB);
        Sink(session) = sink;
        var tracker = Tracker(session);
        tracker.SendChunkCompleted = (run, turn, id) =>
        {
            events.Add($"ack={run}/{turn}/{id}");
            return Task.CompletedTask;
        };
        tracker.SendCompleted = (run, turn) =>
        {
            events.Add($"done={run}/{turn}");
            return Task.CompletedTask;
        };

        Enqueue(session, Enumerable.Repeat((byte)1, 400).ToArray(), "r", "A", 1);
        if (!lateA)
        {
            tracker.OnAudioDone("r", "A");
        }
        Enqueue(session, Enumerable.Repeat((byte)2, 960).ToArray(), "r", "B", 1);
        tracker.OnAudioDone("r", "B");
        if (lateA)
        {
            tracker.OnAudioDone("r", "A");
        }
        await PlayAsync(session, stop.Token);
        const string a = "A400+B0 ack=r/A/1 done=r/A";
        string b = acceptedB == 960 ? "A0+B960 ack=r/B/1 done=r/B" : "A0+B960";
        Assert.AreEqual(lateA ? $"{b} {a}" : $"{a} {b}", string.Join(" ", events));
    }

    [TestMethod]
    public async Task Interrupt_DiscardsPendingTail_LateDoneCannotReplayIt()
    {
        await using var writer = new RealtimeFrameWriter(Stream.Null);
        var session = CreateSession(writer);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var events = new List<string>();
        using var sink = new RecordingSink(events, stop);
        Sink(session) = sink;
        var tracker = Tracker(session);
        tracker.SendCompleted = (_, turn) =>
        {
            events.Add(turn);
            return Task.CompletedTask;
        };
        Enqueue(session, Enumerable.Repeat((byte)1, 400).ToArray(), "r", "A", 1);
        Interrupt(session, "explicitCancel");
        tracker.OnAudioDone("r", "A");
        Enqueue(session, Enumerable.Repeat((byte)2, 960).ToArray(), "r", "B", 1);
        tracker.OnAudioDone("r", "B");
        await PlayAsync(session, stop.Token);
        Assert.AreEqual("A0+B960 B", string.Join(" ", events));
    }

    [TestMethod]
    [DataRow(false, "A400+B560 ack=7 ack=9 done")]
    [DataRow(true, "A400+B560")]
    public async Task CrossChunkFrame_GenerationChange_CreditsAllOrNothing(bool staleAtPlayReturn, string expected)
    {
        await using var writer = new RealtimeFrameWriter(Stream.Null);
        var session = CreateSession(writer);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var events = new List<string>();
        using var sink = new RecordingSink(events, stop);
        Sink(session) = sink;
        var tracker = Tracker(session);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        void Pause()
        {
            entered.TrySetResult();
            Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)), "等待切换代次超时");
        }

        // RecordingSink 在含 B 的 Play 返回前同步取消；另一条路径停在首个 ACK。
        using var registration = staleAtPlayReturn ? stop.Token.Register(Pause) : default;
        tracker.SendChunkCompleted = (_, _, id) =>
        {
            events.Add($"ack={id}");
            if (!staleAtPlayReturn && id == 7)
            {
                Pause();
            }
            return Task.CompletedTask;
        };
        tracker.SendCompleted = (_, _) =>
        {
            events.Add("done");
            return Task.CompletedTask;
        };
        Enqueue(session, Enumerable.Repeat((byte)1, 400).ToArray(), "r", "A", 7);
        Enqueue(session, Enumerable.Repeat((byte)2, 560).ToArray(), "r", "A", 9);
        tracker.OnAudioDone("r", "A");
        var play = Task.Run(() => PlayAsync(session, stop.Token));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Run(tracker.AdvanceGeneration).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            release.Set();
            await play;
        }
        Assert.AreEqual(expected, string.Join(" ", events));
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InterruptPlayback")]
    private static extern void Interrupt(RealtimeSession session, string reason);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ResetPlayback")]
    private static extern void ResetPlayback(RealtimeSession session);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_playbackQueue")]
    private static extern ref PlaybackQueue<PlaybackItem> Queue(RealtimeSession session);

    private sealed class RecordingSink(List<string> events, CancellationTokenSource stop, int? firstWrite = null, int? acceptedB = null, int? tailWrite = null) : IPlaybackSink
    {
        private int _writes;
        public bool IsSupported => true;
        public string DeviceName => "memory";
        public int PlaybackSampleRate => 24000;
        public long PlayedFrames { get; private set; }
        public long DroppedFrames => 0;

        public int Play(ReadOnlySpan<byte> pcm24)
        {
            int a = pcm24.Count((byte)1);
            int b = pcm24.Count((byte)2);
            events.Add($"A{a}+B{b}");
            if (tailWrite.HasValue)
            {
                Assert.AreEqual(960, pcm24.Length);
                Assert.IsTrue(pcm24[..400].IndexOfAnyExcept((byte)1) < 0);
                Assert.IsTrue(pcm24[400..].IndexOfAnyExcept((byte)0) < 0);
                stop.Cancel();
                PlayedFrames += tailWrite.Value / 2;
                return tailWrite.Value;
            }

            // 播放循环会在本帧记账后检查取消，保留首次消费 B 时的回执现场。
            if (firstWrite.HasValue && PlayedFrames == 0)
            {
                PlayedFrames += firstWrite.Value / 2;
                return firstWrite.Value;
            }

            _writes++;
            if (acceptedB.HasValue ? _writes == 2 : b > 0)
            {
                stop.Cancel();
            }

            int written = b > 0 ? acceptedB ?? pcm24.Length : pcm24.Length;
            PlayedFrames += written / 2;
            return written;
        }

        public void Reset() { }
        public void Dispose() { }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern RealtimeSession CreateSession(RealtimeFrameWriter writer);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_sink")]
    private static extern ref IPlaybackSink? Sink(RealtimeSession session);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_playbackTracker")]
    private static extern ref PlaybackTracker Tracker(RealtimeSession session);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "EnqueueOutputAudio")]
    private static extern void Enqueue(RealtimeSession session, ReadOnlyMemory<byte> pcm,
        string runId, string turnId, long chunkId);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PlaybackLoopAsync")]
    private static extern Task PlayAsync(RealtimeSession session, CancellationToken ct);
}
