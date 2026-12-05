using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

/// <summary>
/// 预热必须同时覆盖转写与整理。回归背景：旧实现只调 <c>IAsrEngine.WarmupAsync</c>，
/// 转写走供应商或 HTTP 时那次调用完全不碰本地宿主，于是「线上转写 + 本地整理」
/// 这一档的整理永远拿不到已加载模型，用户每次整理都只看到「整理失败，已保留原文」。
/// </summary>
[TestClass]
public sealed class WarmupCoordinatorTests
{
    [TestMethod]
    public async Task 转写就绪但整理未预热时必须把整理也叫起来()
    {
        var asr = new CountingAsr { State = EngineState.Unloaded };
        var polish = new CountingPolish();
        var coordinator = new WarmupCoordinator(asr, polish, NullLogger<WarmupCoordinator>.Instance);

        var begun = coordinator.Begin();
        var ok = await coordinator.WaitAsync(begun.Token, CancellationToken.None);

        Assert.IsTrue(ok, "转写与整理都预热完才算成功");
        Assert.AreEqual(1, asr.Warmups, "转写必须预热一次");
        Assert.AreEqual(1, polish.Warmups, "整理必须预热一次，否则本地整理拿不到模型");
    }

    [TestMethod]
    public async Task 整理预热失败不应让整次预热判死()
    {
        var asr = new CountingAsr { State = EngineState.Unloaded };
        var polish = new CountingPolish { ThrowOnWarmup = new AsrLoadException("整理模型加载失败（测试）") };
        var coordinator = new WarmupCoordinator(asr, polish, NullLogger<WarmupCoordinator>.Instance);

        var begun = coordinator.Begin();
        var ok = await coordinator.WaitAsync(begun.Token, CancellationToken.None);

        Assert.IsTrue(ok, "转写可用就该让用户先能说话，整理失败在真正整理时再提示");
        Assert.AreEqual(1, polish.Warmups);
    }

    [TestMethod]
    public async Task 没有整理引擎时只看转写()
    {
        var asr = new CountingAsr { State = EngineState.Unloaded };
        var coordinator = new WarmupCoordinator(asr, NullLogger<WarmupCoordinator>.Instance);

        var begun = coordinator.Begin();
        var ok = await coordinator.WaitAsync(begun.Token, CancellationToken.None);

        Assert.IsTrue(ok);
        Assert.AreEqual(1, asr.Warmups);
    }

    /// <summary>
    /// 并发 Begin 必须合并为一次加载。
    /// 注意：预热完成后再次 Begin 是允许重跑的（各引擎自身幂等），这里只验证并发合并不重复。
    /// </summary>
    [TestMethod]
    public async Task 并发_Begin_合并为一次预热()
    {
        var asr = new SlowAsr();
        var polish = new CountingPolish();
        var coordinator = new WarmupCoordinator(asr, polish, NullLogger<WarmupCoordinator>.Instance);

        var first = coordinator.Begin();
        var second = coordinator.Begin();

        Assert.AreEqual(first.Token, second.Token, "加载中的重复 Begin 应返回同一个 token");
        Assert.IsFalse(second.IsNew, "加载中的重复 Begin 不应开新任务");

        await coordinator.WaitAsync(first.Token, CancellationToken.None);
        Assert.AreEqual(1, asr.Warmups);
        Assert.AreEqual(1, polish.Warmups);
    }

    /// <summary>预热会真的等一下，好让第二个 Begin 落在加载过程中。</summary>
    private sealed class SlowAsr : IAsrEngine
    {
        public EngineState State { get; private set; } = EngineState.Unloaded;

        public int Warmups { get; private set; }

        public async Task WarmupAsync(CancellationToken ct)
        {
            Warmups++;
            await Task.Delay(50, ct);
            State = EngineState.Ready;
        }

        public Task<TranscriptionResult> TranscribeAsync(
            ReadOnlyMemory<float> samples,
            string biasContext,
            CancellationToken ct) =>
            Task.FromResult(new TranscriptionResult { Text = "", ElapsedMs = 1 });

        public Task UnloadAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CountingAsr : IAsrEngine
    {
        private EngineState _state;

        public EngineState State
        {
            get => _state;
            set => _state = value;
        }

        public int Warmups { get; private set; }

        public Task WarmupAsync(CancellationToken ct)
        {
            Warmups++;
            _state = EngineState.Ready;
            return Task.CompletedTask;
        }

        public Task<TranscriptionResult> TranscribeAsync(
            ReadOnlyMemory<float> samples,
            string biasContext,
            CancellationToken ct) =>
            Task.FromResult(new TranscriptionResult { Text = "", ElapsedMs = 1 });

        public Task UnloadAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CountingPolish : IPolishEngine
    {
        public bool IsAvailable { get; private set; }

        public int Warmups { get; private set; }

        public Exception? ThrowOnWarmup { get; init; }

        public Task WarmupAsync(CancellationToken ct)
        {
            Warmups++;
            if (ThrowOnWarmup is not null)
            {
                throw ThrowOnWarmup;
            }

            IsAvailable = true;
            return Task.CompletedTask;
        }

        public Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct) =>
            Task.FromResult(new PolishResult { Text = text, Mode = mode });

        public Task<string> ExtractAsync(string text, string systemPrompt, int maxTokens, CancellationToken ct) =>
            Task.FromResult(text);

        public Task<string> ReminderChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct) =>
            Task.FromResult(string.Empty);
    }
}
