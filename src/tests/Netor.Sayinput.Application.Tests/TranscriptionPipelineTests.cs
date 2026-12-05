using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

/// <summary>
/// 转写管线对空结果的归类与短句补静音。
/// <para>
/// 回归背景：日志里 6 次「转写引擎出错：AsrInferenceException: 转写结果为空。」全部来自
/// 0.3–0.5 秒的短句。引擎行为没错（契约禁止用空文本表示成功），
/// 错在这里把「没听到字」并进了 <c>EngineError</c>，面板于是报成引擎故障。
/// </para>
/// </summary>
[TestClass]
public sealed class TranscriptionPipelineTests
{
    private const int Rate = 16000;

    [TestMethod]
    public async Task 引擎空结果归为没听到字而不是引擎故障()
    {
        var asr = new FakeAsrEngine((_, _) => throw new AsrEmptyResultException(0.32));
        var outcome = await RunAsync(asr, Speech(0.8));

        var dropped = (TranscriptionOutcome.Dropped)outcome;
        Assert.AreEqual(DropReason.NoSpeech, dropped.Reason);
    }

    [TestMethod]
    public async Task 空结果带出原段时长而不是补后的时长()
    {
        // 补静音会把送进引擎的长度改掉，排查时需要的是「用户实际说了多长」。
        var asr = new FakeAsrEngine((_, _) => throw new AsrEmptyResultException(0.60));
        var outcome = await RunAsync(asr, Speech(0.8));

        var dropped = (TranscriptionOutcome.Dropped)outcome;
        StringAssert.Contains(dropped.Detail ?? string.Empty, "0.80");
    }

    [TestMethod]
    public async Task 其他推理失败仍是引擎故障()
    {
        // 只有「空结果」换类，别的故障必须保持原样，否则真实故障会被误报成「再说一遍」。
        var asr = new FakeAsrEngine((_, _) => throw new AsrInferenceException("推理引擎未就绪。"));
        var outcome = await RunAsync(asr, Speech(0.8));

        var dropped = (TranscriptionOutcome.Dropped)outcome;
        Assert.AreEqual(DropReason.EngineError, dropped.Reason);
        StringAssert.Contains(dropped.Detail ?? string.Empty, "推理引擎未就绪");
    }

    [TestMethod]
    public async Task 短句送进引擎前补头部静音锚点()
    {
        // 实测真正起作用的是开头那段静音：只把总长拉长到 1.2 秒仍然空结果，
        // 前置 20 毫秒静音、总长 0.32 秒反而能出字。这里锁住「首样本不再是语音」。
        float[]? sent = null;
        var asr = new FakeAsrEngine((samples, _) =>
        {
            sent = samples.ToArray();
            return Ok("好");
        });

        await RunAsync(asr, Speech(0.3));

        var head = (int)(Rate * SpeechPadding.HeadSilenceSeconds);
        CollectionAssert.AreEqual(new float[head], sent![..head], "开头必须是静音锚点");
        Assert.IsTrue(sent.Length >= (int)(Rate * SpeechPadding.MinTranscribeSeconds));
    }

    [TestMethod]
    public async Task 长句不补静音()
    {
        int? sent = null;
        var asr = new FakeAsrEngine((samples, _) =>
        {
            sent = samples.Length;
            return Ok("这段话说得够长，不需要补静音。");
        });

        await RunAsync(asr, Speech(1.5));

        Assert.AreEqual((int)(Rate * 1.5), sent);
    }

    [TestMethod]
    public async Task 补静音后仍走完整过滤链()
    {
        // 补静音不能让整句变成「有效」，纯标点依然要在有效字这一步被挡下来。
        var asr = new FakeAsrEngine((_, _) => Ok("。"));
        var outcome = await RunAsync(asr, Speech(0.3));

        var dropped = (TranscriptionOutcome.Dropped)outcome;
        Assert.AreEqual(DropReason.NoValidChars, dropped.Reason);
    }

    [TestMethod]
    public async Task 正常转写走成功分支()
    {
        var asr = new FakeAsrEngine((_, _) => Ok("可以谈定制的问题。"));
        var outcome = await RunAsync(asr, Speech(1.2));

        Assert.IsInstanceOfType<TranscriptionOutcome.Success>(outcome);
        Assert.AreEqual("可以谈定制的问题。", ((TranscriptionOutcome.Success)outcome).Result.Text);
    }

    private static Task<TranscriptionOutcome> RunAsync(IAsrEngine asr, float[] samples)
    {
        var pipeline = new TranscriptionPipeline(asr, new BiasComposer(), new NoopHotwords(), new AppOptions());
        var segment = new AudioSegment
        {
            Samples = samples,
            SampleRate = Rate,
            CapturedAt = DateTimeOffset.UnixEpoch,
            VoicedSeconds = samples.Length / (double)Rate,
        };
        return pipeline.RunAsync(segment, AppState.Listening, CancellationToken.None);
    }

    private static TranscriptionResult Ok(string text) => new()
    {
        Text = text,
        Confidence = 0.95,
        ElapsedMs = 100,
    };

    /// <summary>0.2 幅度的方波，峰值过得了 minSpeechPeak。</summary>
    private static float[] Speech(double seconds)
    {
        var length = (int)(Rate * seconds);
        var buffer = new float[length];
        for (var i = 0; i < length; i++)
        {
            buffer[i] = (i / 160 % 2 == 0) ? 0.2f : -0.2f;
        }

        return buffer;
    }

    private sealed class FakeAsrEngine(
        Func<ReadOnlyMemory<float>, string, TranscriptionResult> behavior) : IAsrEngine
    {
        public EngineState State => EngineState.Ready;

        public Task WarmupAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<TranscriptionResult> TranscribeAsync(
            ReadOnlyMemory<float> samples,
            string biasContext,
            CancellationToken ct) => Task.FromResult(behavior(samples, biasContext));

        public Task UnloadAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoopHotwords : IHotwordProvider
    {
        public HotwordSnapshot Capture() => new([], [], []);

        public Task RefreshScreenAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<string>> GetBiasTermsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public void RecordSent(string text)
        {
        }

        public Task DistillAsync(Func<bool> shouldContinue, CancellationToken ct) => Task.CompletedTask;
    }
}
