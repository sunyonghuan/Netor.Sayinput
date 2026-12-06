using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.Speech;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Application.Tests;

/// <summary>
/// 边录边推的协调器（语音识别/策划/02 §4–§5）。
/// 断言集中在三条不能破的性质上：快照是覆盖式的、终稿才是文本来源、暂存段不跨会话残留。
/// </summary>
[TestClass]
public sealed class StreamingTranscriptionCoordinatorTests
{
    [TestMethod]
    public void TryStart_WhenStreamingTranscribeOff_DoesNotCreateSession()
    {
        var source = new FakeSource();
        var coordinator = Create(source, new AppOptions { Asr = new AsrOptions { StreamingTranscribe = false } });

        Assert.IsFalse(coordinator.TryStart(""));
        Assert.AreEqual(0, source.Created);
        Assert.IsFalse(coordinator.IsActive);
    }

    [TestMethod]
    public void TryStart_WhenPreviewOff_StillStreamsButDoesNotPublishDraft()
    {
        // 两个开关相互独立：关掉预览只影响上屏，识别照样要早开始，
        // 否则关掉草稿会顺带把「按住即识别」也关掉，用户看到的是「设置没生效」。
        var source = new FakeSource();
        var sink = new RecordingPreview();
        var coordinator = Create(
            source,
            new AppOptions { Asr = new AsrOptions { StreamingTranscribe = true, StreamingPreview = false } },
            sink);

        Assert.IsTrue(coordinator.TryStart(""));
        source.Session.Emit(new SpeechStreamEvent.Partial(0, 1, "今天下午"));
        Assert.AreEqual(0, sink.Published.Count);
    }

    [TestMethod]
    public async Task SealAsync_PartialSnapshotReplacesInsteadOfAppending()
    {
        var source = new FakeSource();
        var sink = new RecordingPreview();
        var coordinator = Create(source, StreamOn(), sink);

        coordinator.TryStart("");
        source.Session.Emit(new SpeechStreamEvent.Partial(0, 1, "今天下午"));
        source.Session.Emit(new SpeechStreamEvent.Partial(0, 2, "今天下午三点"));
        source.Session.Emit(new SpeechStreamEvent.Final(0, 3, "今天下午三点开会。", null));
        source.Session.Complete();

        var text = await coordinator.SealAsync(CancellationToken.None);

        Assert.AreEqual("今天下午三点开会。", text);
        // 最后一条快照必须是「覆盖」的结果，不能出现「今天下午今天下午三点」这种拼接。
        Assert.IsTrue(
            sink.Published.Any(p => p.Draft == "今天下午三点"),
            "Partial 快照必须原样整条替换，不能与上一条拼接");
        Assert.IsFalse(sink.Published.Any(p => p.Draft.Contains("今天下午今天下午", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task SealAsync_NoFinal_ReturnsNullAndKeepsHeldSegmentsReplayable()
    {
        var source = new FakeSource();
        var coordinator = Create(source, StreamOn());
        var segment = Segment();

        coordinator.TryStart("");
        coordinator.HoldSegment(segment);
        // 上游什么都没给就结束：终稿拿不到，必须让调用方看到 null 才能退回整段转写。
        source.Session.Complete();

        var text = await coordinator.SealAsync(CancellationToken.None);

        Assert.IsNull(text);
        // 终稿拿不到时暂存段必须还能取出来，否则这句音频就彻底丢了。
        var held = coordinator.TakeHeldSegments();
        Assert.HasCount(1, held);
        Assert.AreSame(segment, held[0]);
    }

    [TestMethod]
    public async Task SealAsync_WithFinal_DropsHeldSegments()
    {
        var source = new FakeSource();
        var coordinator = Create(source, StreamOn());

        coordinator.TryStart("");
        coordinator.HoldSegment(Segment());
        source.Session.Emit(new SpeechStreamEvent.Final(0, 1, "开会。", null));
        source.Session.Complete();

        var text = await coordinator.SealAsync(CancellationToken.None);

        Assert.AreEqual("开会。", text);
        // 成功路径下暂存段是冗余的（音频已经随流推上去），留着只会漏到下一次按压。
        Assert.HasCount(0, coordinator.TakeHeldSegments());
    }

    [TestMethod]
    public async Task TryStart_ClearsHeldSegmentsFromPreviousPress()
    {
        var source = new FakeSource();
        var coordinator = Create(source, StreamOn());

        coordinator.TryStart("");
        coordinator.HoldSegment(Segment());
        await coordinator.CancelAsync(CancellationToken.None);

        coordinator.TryStart("");
        // 上一次按压的音频绝不能成为这一次的兜底：那会把上一句转出来。
        Assert.HasCount(0, coordinator.TakeHeldSegments());
    }

    [TestMethod]
    public void HoldSegment_WithoutActiveSession_IsIgnored()
    {
        var source = new FakeSource();
        var coordinator = Create(source, StreamOn());

        coordinator.HoldSegment(Segment());

        Assert.HasCount(0, coordinator.TakeHeldSegments());
    }

    [TestMethod]
    public void CanStreamFalse_MakesTryStartFalse()
    {
        var source = new FakeSource { CanStream = false };
        var coordinator = Create(source, StreamOn());

        Assert.IsFalse(coordinator.TryStart(""));
        Assert.AreEqual(0, source.Created);
    }

    private static AppOptions StreamOn() => new()
    {
        Asr = new AsrOptions { StreamingTranscribe = true, StreamingPreview = true },
    };

    private static StreamingTranscriptionCoordinator Create(
        IStreamingAsrSource source,
        AppOptions options,
        ITranscriptionPreviewSink? sink = null) =>
        new(source, sink, options, NullLogger<StreamingTranscriptionCoordinator>.Instance);

    private static AudioSegment Segment() => new()
    {
        Samples = new float[] { 0.1f, 0.2f },
        SampleRate = 16_000,
        CapturedAt = DateTimeOffset.UnixEpoch,
        VoicedSeconds = 0.5,
    };

    private sealed class FakeSource : IStreamingAsrSource
    {
        public FakeSession Session { get; } = new();

        public int Created { get; private set; }

        public bool CanStream { get; init; } = true;

        public IStreamingAsrSession CreateSession()
        {
            Created++;
            return Session;
        }
    }

    /// <summary>受控的上游：测试自己决定什么时候发哪条事件。</summary>
    private sealed class FakeSession : IStreamingAsrSession
    {
        private readonly System.Threading.Channels.Channel<SpeechStreamEvent> _events =
            System.Threading.Channels.Channel.CreateUnbounded<SpeechStreamEvent>();

        public bool IsStarted { get; private set; }

        public Task StartAsync(SpeechSessionOptions options, CancellationToken ct)
        {
            IsStarted = true;
            return Task.CompletedTask;
        }

        public void Push(ReadOnlySpan<float> samples, int sampleRate)
        {
        }

        public IAsyncEnumerable<SpeechStreamEvent> ReadAsync(CancellationToken ct) =>
            _events.Reader.ReadAllAsync(ct);

        public Task SealAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            _events.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }

        public void Emit(SpeechStreamEvent evt) => _events.Writer.TryWrite(evt);

        public void Complete() => _events.Writer.TryComplete();
    }

    private sealed class RecordingPreview : ITranscriptionPreviewSink
    {
        public List<TranscriptionPreview> Published { get; } = [];

        public int Completed { get; private set; }

        public void Publish(TranscriptionPreview preview) => Published.Add(preview);

        public void Complete() => Completed++;
    }
}
