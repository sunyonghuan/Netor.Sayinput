using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 供应商引擎的实时预览转发与降级（L1 AC-6、AC-7、AC-8，语音识别/策划/01 §7.2–§7.3）。
/// <para>
/// 三条边界：<c>partial=none</c> 时一次都不 Publish；声明流式却不给 Partial 时只降级一次；
/// 未注入 Sink（进程内或用户关了开关）时行为与改动前完全一致。
/// </para>
/// </summary>
[TestClass]
public sealed class ProviderAsrEnginePreviewTests
{
    [TestMethod]
    public async Task 快照模式把每条Partial原样转发并只覆盖()
    {
        var sink = new RecordingSink();
        var stream = new ScriptedStream
        {
            Partials = ["今天下午三点", "今天下午三点开会"],
            Finals = ["今天下午三点开会。"],
        };
        var engine = NewEngine(stream, Capabilities(PartialMode.Snapshot, streaming: true), sink);

        await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);

        Assert.AreEqual(3, sink.Published.Count, "两条 Partial + 一条 Final 各推一次");
        Assert.AreEqual("今天下午三点", sink.Published[0].Draft);
        Assert.AreEqual("今天下午三点开会", sink.Published[1].Draft, "第二条必须是整段快照，不能拼接");
        Assert.AreEqual("今天下午三点开会。", sink.Published[2].Commit, "Final 进来后草稿清空、转成前缀");
        Assert.AreEqual(string.Empty, sink.Published[2].Draft);
        Assert.AreEqual(0, sink.Completes, "引擎不负责 Complete：收尾要等文字落进缓冲，否则会闪一帧空白");
    }

    [TestMethod]
    public async Task 一段内多个Final依次累加成前缀()
    {
        var sink = new RecordingSink();
        var stream = new ScriptedStream
        {
            Partials = ["第一句"],
            Finals = ["第一句。", "第二句。"],
        };
        var engine = NewEngine(stream, Capabilities(PartialMode.Snapshot, streaming: true), sink);

        await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);

        Assert.AreEqual("第一句。第二句。", sink.Published[^1].Commit);
        Assert.AreEqual(string.Empty, sink.Published[^1].Draft);
    }

    [TestMethod]
    public async Task partial为none时一次都不转发()
    {
        var sink = new RecordingSink();
        var stream = new ScriptedStream
        {
            Partials = ["不该出现的草稿"],
            Finals = ["终稿"],
        };
        var engine = NewEngine(stream, Capabilities(PartialMode.None, streaming: true), sink);

        var result = await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);

        Assert.AreEqual("终稿", result.Text, "终稿仍然正确");
        Assert.AreEqual(0, sink.Published.Count, "AC-6：partial=none 行为必须与 L0 完全一致");
        Assert.AreEqual(0, sink.Completes);
    }

    [TestMethod]
    public async Task 未声明流式时一次都不转发()
    {
        var sink = new RecordingSink();
        var stream = new ScriptedStream
        {
            Partials = ["草稿"],
            Finals = ["终稿"],
        };
        var engine = NewEngine(stream, Capabilities(PartialMode.Snapshot, streaming: false), sink);

        await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);

        Assert.AreEqual(0, sink.Published.Count);
    }

    [TestMethod]
    public async Task 未注入Sink时行为不变()
    {
        var stream = new ScriptedStream
        {
            Partials = ["草稿"],
            Finals = ["终稿"],
        };
        var engine = NewEngine(stream, Capabilities(PartialMode.Snapshot, streaming: true), sink: null);

        var result = await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);

        // AC-8 的等价断言：进程内引擎与「用户关掉预览」都不注入 Sink，两条路径都得原样返回终稿。
        Assert.AreEqual("终稿", result.Text);
    }

    [TestMethod]
    public async Task 声明流式却不出Partial时只降级一次()
    {
        var sink = new RecordingSink();
        var stream = new ScriptedStream
        {
            Partials = [],
            Finals = ["终稿一"],
        };
        var engine = NewEngine(stream, Capabilities(PartialMode.Snapshot, streaming: true), sink);

        await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);
        Assert.AreEqual(0, sink.Published.Count, "没有任何 Partial，自然没有预览");

        // 第二段开始前仍会走一遍判定，但已被标记为不可用，不会再尝试。
        await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);
        Assert.AreEqual(0, sink.Published.Count);
    }

    [TestMethod]
    public async Task 声明流式却不出Partial时终稿不受影响()
    {
        var sink = new RecordingSink();
        var stream = new ScriptedStream { Partials = [], Finals = ["终稿"] };
        var engine = NewEngine(stream, Capabilities(PartialMode.Snapshot, streaming: true), sink);

        var result = await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);

        Assert.AreEqual("终稿", result.Text, "AC-7：降级只影响预览，不能动终稿");
    }

    private static ProviderAsrEngine NewEngine(
        ISpeechStreamClient stream,
        ProviderCapabilities capabilities,
        ITranscriptionPreviewSink? sink) =>
        new(
            new FixedRegistry(capabilities),
            stream,
            NullLogger<ProviderAsrEngine>.Instance,
            fallback: null,
            time: null,
            preview: sink);

    private static ProviderCapabilities Capabilities(PartialMode partial, bool streaming) =>
        new() { Partial = partial, Streaming = streaming };

    private static ReadOnlyMemory<float> Pcm()
    {
        var samples = new float[1600];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = 0.1f;
        }

        return samples;
    }

    private sealed class RecordingSink : ITranscriptionPreviewSink
    {
        public List<TranscriptionPreview> Published { get; } = [];

        public int Completes { get; private set; }

        public void Publish(TranscriptionPreview preview) => Published.Add(preview);

        public void Complete() => Completes++;
    }

    private sealed class FixedRegistry(ProviderCapabilities capabilities) : IProviderRegistry
    {
        private readonly ProviderDescriptor _descriptor = new()
        {
            Id = "fake",
            Name = "Fake",
            Version = "1.0.0",
            DirectoryPath = Path.GetTempPath(),
            Runtimes = [],
            Capabilities = capabilities,
            Fields = [],
        };

        public IReadOnlyList<RegisteredProvider> Scan() => Providers;

        public IReadOnlyList<RegisteredProvider> Providers =>
            [new RegisteredProvider { Descriptor = _descriptor, Availability = ProviderAvailability.Available }];

        public ProviderDescriptor? Active(ProviderSlot slot) => slot == ProviderSlot.Asr ? _descriptor : null;

        public void SetActive(ProviderSlot slot, string? providerId)
        {
        }
    }

    private sealed class ScriptedStream : ISpeechStreamClient
    {
        public IReadOnlyList<string> Partials { get; init; } = [];

        public IReadOnlyList<string> Finals { get; init; } = [];

        public ProcessState State { get; private set; } = ProcessState.Stopped;

        public string? StatusMessage => null;

        public Task StartAsync(ProviderDescriptor provider, CancellationToken cancellationToken)
        {
            State = ProcessState.Ready;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async IAsyncEnumerable<SpeechStreamEvent> StreamAsync(
            SpeechSessionOptions options,
            IAsyncEnumerable<ReadOnlyMemory<byte>> audio,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var _ in audio.WithCancellation(cancellationToken))
            {
            }

            var seq = 0;
            foreach (var text in Partials)
            {
                yield return new SpeechStreamEvent.Partial(0, seq++, text);
            }

            var segment = 0;
            foreach (var text in Finals)
            {
                yield return new SpeechStreamEvent.Final(segment++, seq++, text, null);
            }

            yield return new SpeechStreamEvent.Closed("done", 0, 0);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
