using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 供应商回落后必须能自愈。回归背景：旧实现一旦 <c>_usingFallback = true</c>，
/// <c>TranscribeAsync</c> 入口就直接走兜底引擎，供应商恢复了也不会再试，
/// 用户重新选一个可用供应商仍然只得到进程内结果，看起来像「选择没生效」。
/// </summary>
[TestClass]
public sealed class ProviderAsrEngineFallbackTests
{
    [TestMethod]
    public async Task 回落后到点会重新尝试供应商()
    {
        var time = new ManualTime();
        var stream = new ScriptedStream { FailStarts = 1 };
        var fallback = new FakeEngine("进程内结果");
        var engine = new ProviderAsrEngine(
            new SingleProviderRegistry(),
            stream,
            NullLogger<ProviderAsrEngine>.Instance,
            fallback,
            time);

        var first = await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);
        Assert.AreEqual("进程内结果", first.Text, "供应商启动失败时先用兜底引擎把这一句做完");
        Assert.IsTrue(engine.IsUsingFallback, "供应商启动失败应进入回落");
        Assert.AreEqual(1, stream.StartCalls);

        // 退避期内不再拉起子进程。
        await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);
        Assert.AreEqual(1, stream.StartCalls, "退避期内不得反复拉起子进程");

        // 越过首次退避（5 秒）后应重试供应商，并恢复正常路径。
        time.Advance(TimeSpan.FromSeconds(6));
        var result = await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);

        Assert.AreEqual(2, stream.StartCalls, "到点必须重新尝试供应商");
        Assert.IsFalse(engine.IsUsingFallback, "供应商恢复后不应继续粘在兜底引擎上");
        Assert.AreEqual("供应商结果", result.Text);
    }

    [TestMethod]
    public async Task 供应商一直不可用时按退避推后而不是每次重试()
    {
        var time = new ManualTime();
        var stream = new ScriptedStream { FailStarts = int.MaxValue };
        var engine = new ProviderAsrEngine(
            new SingleProviderRegistry(),
            stream,
            NullLogger<ProviderAsrEngine>.Instance,
            new FakeEngine("兜底"),
            time);

        var first = await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);
        Assert.AreEqual("兜底", first.Text);
        Assert.AreEqual(1, stream.StartCalls);

        // 首次退避 5 秒：4 秒时还不该重试。
        time.Advance(TimeSpan.FromSeconds(4));
        await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);
        Assert.AreEqual(1, stream.StartCalls, "首次退避 5 秒，4 秒时不该重试");

        // 越过 5 秒会重试一次；失败后间隔翻倍到 10 秒（t=6 失败，下次 t=16）。
        time.Advance(TimeSpan.FromSeconds(2));
        await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);
        Assert.AreEqual(2, stream.StartCalls, "越过首次退避必须重试一次");

        time.Advance(TimeSpan.FromSeconds(6));
        await engine.TranscribeAsync(Pcm(), string.Empty, CancellationToken.None);
        Assert.AreEqual(2, stream.StartCalls, "第二次退避应为 10 秒，6 秒时不该重试");
    }

    private static ReadOnlyMemory<float> Pcm()
    {
        var samples = new float[1600];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = 0.1f;
        }

        return samples;
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class SingleProviderRegistry : IProviderRegistry
    {
        private readonly ProviderDescriptor _descriptor = new()
        {
            Id = "fake",
            Name = "Fake",
            Version = "1.0.0",
            DirectoryPath = Path.GetTempPath(),
            Runtimes = [],
            Capabilities = new ProviderCapabilities(),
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
        private int _starts;

        public int FailStarts { get; init; }

        public int StartCalls => Volatile.Read(ref _starts);

        public ProcessState State { get; private set; } = ProcessState.Stopped;

        public string? StatusMessage => null;

        public Task StartAsync(ProviderDescriptor provider, CancellationToken cancellationToken)
        {
            var attempt = Interlocked.Increment(ref _starts);
            if (attempt <= FailStarts)
            {
                State = ProcessState.Failed;
                throw new SpeechStreamStartException("子进程启动失败（测试）");
            }

            State = ProcessState.Ready;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async IAsyncEnumerable<SpeechStreamEvent> StreamAsync(
            SpeechSessionOptions options,
            IAsyncEnumerable<ReadOnlyMemory<byte>> audio,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            // 把上行音频读完，避免生产端背压挂住。
            await foreach (var _ in audio.WithCancellation(cancellationToken))
            {
            }

            yield return new SpeechStreamEvent.Final(1, 0, "供应商结果", null);
            yield return new SpeechStreamEvent.Closed("done", 0, 0);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeEngine(string text) : IAsrEngine
    {
        public EngineState State => EngineState.Ready;

        public Task WarmupAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<TranscriptionResult> TranscribeAsync(
            ReadOnlyMemory<float> samples,
            string biasContext,
            CancellationToken ct) =>
            Task.FromResult(new TranscriptionResult { Text = text, ElapsedMs = 1 });

        public Task UnloadAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
