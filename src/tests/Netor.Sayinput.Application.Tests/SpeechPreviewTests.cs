using Netor.Sayinput.Application.Speech;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

/// <summary>
/// 设置页试听（FR-TTS-03 的可验证入口）。
/// 回归背景：改语速后想知道音色如何，只能保存、触发一次播报、再回来改，来回试听成本高；
/// 试听必须用未保存草稿，且不得污染预加载的提示音缓存。
/// </summary>
[TestClass]
public sealed class SpeechPreviewTests
{
    [TestMethod]
    public async Task 试听用草稿语速且不写缓存()
    {
        var synth = new RecordingSynth();
        var settings = new HolderSettings(new AppOptions
        {
            Speech = new SpeechOptions { Rate = 1.0 },
        });
        await using var service = Create(synth, new PassPlayer(), settings);

        // 草稿语速 1.6 尚未保存，试听应直接用它。
        await service.PreviewAsync("你好", new SynthesisOptions(Rate: 1.6, Cache: false), CancellationToken.None);

        Assert.AreEqual(1, synth.Calls);
        var options = synth.Options[0];
        Assert.AreEqual(1.6, options.Rate, 0.001, "必须用传入的草稿语速");
        Assert.IsFalse(options.Cache, "草稿试听不得进入缓存");
    }

    [TestMethod]
    public async Task 试听语速为空时回落到已保存配置()
    {
        var synth = new RecordingSynth();
        var settings = new HolderSettings(new AppOptions
        {
            Speech = new SpeechOptions { Rate = 1.25, VoiceName = "zh-CN-YunxiNeural" },
        });
        await using var service = Create(synth, new PassPlayer(), settings);

        await service.PreviewAsync("你好", new SynthesisOptions(Rate: 0), CancellationToken.None);

        Assert.AreEqual(1.25, synth.Options[0].Rate, 0.001);
        Assert.AreEqual("zh-CN-YunxiNeural", synth.Options[0].VoiceName);
    }

    /// <summary>播报总开关关着时点试听不该出声，但必须告诉调用方“确实没出声”。</summary>
    [TestMethod]
    public async Task 播报关闭时试听不出声并返回false()
    {
        var synth = new RecordingSynth();
        var settings = new HolderSettings(new AppOptions { TtsEnabled = false });
        await using var service = Create(synth, new PassPlayer(), settings);

        var spoke = await service.PreviewAsync("你好", new SynthesisOptions(), CancellationToken.None);

        Assert.IsFalse(spoke.Spoke);
        Assert.AreEqual(0, synth.Calls, "关掉播报后不应再调合成器");
    }

    [TestMethod]
    public async Task 合成失败时返回false不抛异常()
    {
        var settings = new HolderSettings(new AppOptions());
        await using var service = Create(new SilentSynth(), new PassPlayer(), settings);

        var spoke = await service.PreviewAsync("你好", new SynthesisOptions(), CancellationToken.None);

        Assert.IsFalse(spoke.Spoke, "合成失败要让界面能显示“没有出声”");
    }

    /// <summary>试听是用户主动点按，不在录音链路上，不参与回声抑制。</summary>
    [TestMethod]
    public async Task 试听不触发回声抑制()
    {
        var echo = new RecordingEcho();
        var settings = new HolderSettings(new AppOptions());
        await using var service = new SpeechService(
            new RecordingSynth(), new PassPlayer(), echo, settings);

        await service.PreviewAsync("你好", new SynthesisOptions(), CancellationToken.None);

        Assert.AreEqual(0, echo.Begins, "试听不应静默麦克风");
        Assert.AreEqual(0, echo.Ends);
    }

    [TestMethod]
    public async Task 空文字不调用合成器()
    {
        var synth = new RecordingSynth();
        await using var service = Create(synth, new PassPlayer(), new HolderSettings(new AppOptions()));

        var spoke = await service.PreviewAsync("   ", new SynthesisOptions(), CancellationToken.None);

        Assert.IsFalse(spoke.Spoke);
        Assert.AreEqual(0, synth.Calls);
        Assert.AreEqual(0, synth.Calls);
    }

    /// <summary>连点两次试听：只应打断前一次，不应把两条声音叠在一起。</summary>
    [TestMethod]
    public async Task 连续试听会打断上一条()
    {
        var synth = new RecordingSynth { Hold = true };
        var player = new PassPlayer();
        await using var service = Create(synth, player, new HolderSettings(new AppOptions()));

        var first = service.PreviewAsync("第一句", new SynthesisOptions(), CancellationToken.None);
        await WaitUntil(() => synth.Calls == 1);
        var second = service.PreviewAsync("第二句", new SynthesisOptions(), CancellationToken.None);

        synth.Release();
        var results = await Task.WhenAll(first, second);

        Assert.IsFalse(results[0].Spoke, "被后一次打断的那次不算出声");
        Assert.IsTrue(results[1].Spoke, "后一次应当正常出声");
        Assert.AreEqual(2, synth.Calls);
    }
    [TestMethod]
    public async Task 试听把草稿后端传下去()
    {
        var synth = new RecordingSynth();
        var settings = new HolderSettings(new AppOptions
        {
            Speech = new SpeechOptions { Backend = "Edge" },
        });
        await using var service = Create(synth, new PassPlayer(), settings);

        // 草稿选了 WindowsSapi，已保存值还是 Edge：试听必须按草稿走。
        await service.PreviewAsync("你好", new SynthesisOptions(Backend: "WindowsSapi", Cache: false), CancellationToken.None);

        Assert.AreEqual("WindowsSapi", synth.Options[0].Backend, "草稿选的后端必须透传到合成器");
    }

    /// <summary>草稿没选后端（空）时不能把空串当覆盖值，否则合成器会走到 Auto。</summary>
    [TestMethod]
    public async Task 试听后端为空时不覆盖已保存值()
    {
        var synth = new RecordingSynth();
        var settings = new HolderSettings(new AppOptions
        {
            Speech = new SpeechOptions { Backend = "Edge" },
        });
        await using var service = Create(synth, new PassPlayer(), settings);

        await service.PreviewAsync("你好", new SynthesisOptions(Rate: 1.2), CancellationToken.None);

        Assert.IsNull(synth.Options[0].Backend, "空后端应保持透明，由合成器回落到已保存配置");
    }

    /// <summary>实际出声的后端要回传给界面：选 Auto 时会沿链降级，用户必须知道真实落点。</summary>
    [TestMethod]
    public async Task 试听返回实际出声的后端()
    {
        var settings = new HolderSettings(new AppOptions());
        await using var service = Create(new RecordingSynth(), new PassPlayer(), settings);

        var result = await service.PreviewAsync("你好", new SynthesisOptions(), CancellationToken.None);

        Assert.IsTrue(result.Spoke);
        Assert.AreEqual("Fake", result.Backend);
    }

    private static SpeechService Create(ISpeechSynthesizer synth, IAudioPlayer player, IAppSettings settings) =>
        new(synth, player, new RecordingEcho(), settings);

    private static async Task WaitUntil(Func<bool> ready)
    {
        for (var i = 0; i < 100 && !ready(); i++)
            await Task.Delay(20);

        Assert.IsTrue(ready());
    }

    private static SynthesizedAudio Sample() =>
        new(new byte[] { 0, 1, 2, 3 }, AudioFormat.WavPcm16);

    private sealed class HolderSettings(AppOptions current) : IAppSettings
    {
        public AppOptions Current { get; } = current;

        public Task SaveAsync(AppOptions options, CancellationToken ct) => Task.CompletedTask;

        public AppOptions Reload() => Current;

        public event EventHandler<AppOptions>? Changed
        {
            add { }
            remove { }
        }
    }

    private sealed class RecordingSynth : ISpeechSynthesizer
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _gate = new();
        private readonly List<SynthesisOptions> _options = [];

        public bool Hold { get; init; }

        public int Calls { get; private set; }

        public List<SynthesisOptions> Options
        {
            get
            {
                lock (_gate)
                    return [.. _options];
            }
        }

        public string ActiveBackend => "Fake";

        public async Task<SynthesizedAudio?> SynthesizeAsync(
            string text,
            SynthesisOptions options,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                Calls++;
                _options.Add(options);
            }

            if (Hold)
                await _release.Task.WaitAsync(cancellationToken);

            return Sample();
        }

        public void Release() => _release.TrySetResult();
    }

    private sealed class SilentSynth : ISpeechSynthesizer
    {
        public string ActiveBackend => "None";

        public Task<SynthesizedAudio?> SynthesizeAsync(
            string text,
            SynthesisOptions options,
            CancellationToken cancellationToken) => Task.FromResult<SynthesizedAudio?>(null);
    }

    private sealed class PassPlayer : IAudioPlayer
    {
        public bool IsPlaying => false;

        public Task PlayAsync(SynthesizedAudio audio, CancellationToken cancellationToken) => Task.CompletedTask;

        public void StopAll()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingEcho : IEchoGuard
    {
        public int Begins;
        public int Ends;

        public bool IsMuted => Begins > Ends;

        public event EventHandler<bool>? MuteChanged { add { } remove { } }

        public void BeginPlayback() => Interlocked.Increment(ref Begins);

        public void EndPlayback(DateTimeOffset endedAt) => Interlocked.Increment(ref Ends);

        public void CancelPlayback()
        {
        }

        public bool IsMutedAt(DateTimeOffset instant) => IsMuted;
    }
}
