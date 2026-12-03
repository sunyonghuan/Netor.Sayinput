using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Speech;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class SpeechSynthesizerTests
{
    [TestMethod]
    public void ResolveEndpoint_AppendsApiPath()
    {
        Assert.AreEqual("https://tts.netor.me/api/tts", HttpSpeechSynthesizer.ResolveEndpoint("https://tts.netor.me/")!.AbsoluteUri);
        Assert.AreEqual("https://tts.netor.me/api/tts", HttpSpeechSynthesizer.ResolveEndpoint("https://tts.netor.me/api/tts")!.AbsoluteUri);
        Assert.IsNull(HttpSpeechSynthesizer.ResolveEndpoint(""));
        Assert.IsNull(HttpSpeechSynthesizer.ResolveEndpoint("ftp://tts.netor.me"));
    }

    [TestMethod]
    public async Task Http_Success_ReturnsWav()
    {
        var wav = SampleWav();
        var handler = new StubHandler { Body = wav.Data.ToArray(), MediaType = "audio/wav" };
        var synth = new HttpSpeechSynthesizer(handler, () => new SpeechOptions { Endpoint = "https://tts.example" });

        var audio = await synth.SynthesizeAsync("你好", new SynthesisOptions(), CancellationToken.None);

        Assert.IsNotNull(audio);
        Assert.AreEqual(AudioFormat.WavPcm16, audio.Format);
        Assert.AreEqual(1, handler.Calls);
        StringAssert.Contains(handler.SeenBody, "\"mode\":\"local\"");
        Assert.AreEqual("/api/tts", handler.SeenPath);
    }

    [TestMethod]
    public async Task Http_ApiKey_SendsBearerAuthorization()
    {
        var handler = new StubHandler { Body = SampleWav().Data.ToArray(), MediaType = "audio/wav" };
        var synth = new HttpSpeechSynthesizer(handler, () => new SpeechOptions
        {
            Endpoint = "https://tts.example",
            ApiKey = "test-key",
        });

        _ = await synth.SynthesizeAsync("你好", new SynthesisOptions(), CancellationToken.None);

        Assert.AreEqual("Bearer test-key", handler.SeenAuthorization);
    }

    [TestMethod]
    public async Task Http_ServerError_ReturnsNull()
    {
        var handler = new StubHandler { Status = HttpStatusCode.BadGateway, Body = SampleWav().Data.ToArray() };
        var synth = new HttpSpeechSynthesizer(handler, () => new SpeechOptions());

        var audio = await synth.SynthesizeAsync("你好", new SynthesisOptions(), CancellationToken.None);

        Assert.IsNull(audio);
    }

    [TestMethod]
    public async Task Http_Mpeg_ReturnsMp3()
    {
        var handler = new StubHandler { Body = [0xFF, 0xFB, 0x10, 0x00], MediaType = "audio/mpeg" };
        var synth = new HttpSpeechSynthesizer(handler, () => new SpeechOptions { PreferOnline = true });

        var audio = await synth.SynthesizeAsync("你好", new SynthesisOptions(PreferOnline: true), CancellationToken.None);

        Assert.IsNotNull(audio);
        Assert.AreEqual(AudioFormat.Mp3, audio.Format);
        StringAssert.Contains(handler.SeenBody, "\"mode\":\"online\"");
    }

    [TestMethod]
    public async Task Composite_PrimarySuccess_DoesNotUseFallback()
    {
        var primary = new ScriptedSynth("Http", SampleWav());
        var fallback = new ScriptedSynth("WindowsSapi", SampleWav());
        var synth = Create(primary, fallback, retryCount: 1);

        var audio = await synth.SynthesizeAsync("到点了", new SynthesisOptions(), CancellationToken.None);

        Assert.IsNotNull(audio);
        Assert.AreEqual("Http", synth.ActiveBackend);
        Assert.AreEqual(1, primary.Calls);
        Assert.AreEqual(0, fallback.Calls);
    }

    [TestMethod]
    public async Task Composite_RetryThenFallback()
    {
        var primary = new ScriptedSynth("Http");
        var fallback = new ScriptedSynth("WindowsSapi", SampleWav());
        var delays = new List<TimeSpan>();
        var synth = Create(primary, fallback, retryCount: 1, delay: (span, _) =>
        {
            delays.Add(span);
            return Task.CompletedTask;
        });

        var audio = await synth.SynthesizeAsync("到点了", new SynthesisOptions(), CancellationToken.None);

        Assert.IsNotNull(audio);
        Assert.AreEqual("WindowsSapi", synth.ActiveBackend);
        Assert.AreEqual(2, primary.Calls);
        Assert.AreEqual(1, fallback.Calls);
        Assert.AreEqual(TimeSpan.FromMilliseconds(200), delays[0]);
    }

    [TestMethod]
    public async Task Composite_BothFail_ReturnsNull()
    {
        var synth = Create(new ScriptedSynth("Http"), new ScriptedSynth("WindowsSapi"), retryCount: 0);

        var audio = await synth.SynthesizeAsync("到点了", new SynthesisOptions(), CancellationToken.None);

        Assert.IsNull(audio);
        Assert.AreEqual("None", synth.ActiveBackend);
    }

    [TestMethod]
    public async Task Composite_PrimaryThrows_UsesFallback()
    {
        var fallback = new ScriptedSynth("Say", SampleWav());
        var synth = Create(new ThrowingSynth(), fallback, retryCount: 0);

        var audio = await synth.SynthesizeAsync("到点了", new SynthesisOptions(), CancellationToken.None);

        Assert.IsNotNull(audio);
        Assert.AreEqual(1, fallback.Calls);
    }

    [TestMethod]
    public async Task Composite_DisabledOrBlank_DoesNotCallBackend()
    {
        var factory = new PairFactory(new ScriptedSynth("Http", SampleWav()), null);
        var disabled = new CompositeSpeechSynthesizer(
            new FixedSettings(new SpeechOptions { Enabled = false }),
            factory);
        var enabled = new CompositeSpeechSynthesizer(new FixedSettings(new SpeechOptions()), factory);

        Assert.IsNull(await disabled.SynthesizeAsync("到点了", new SynthesisOptions(), CancellationToken.None));
        Assert.IsNull(await enabled.SynthesizeAsync("   ", new SynthesisOptions(), CancellationToken.None));
        Assert.AreEqual(0, ((ScriptedSynth)factory.Primary!).Calls);
    }
    /// <summary>
    /// 回归（用户反馈“选了后台合成模式，声音没变”）：
    /// 单次覆盖的后端必须真的进到解析和建链，而不只是被抄进 merged 然后照旧用 speech.backend。
    /// 这里让工厂记录收到的后端种类：已保存为 Auto，单次请求传 WindowsSapi，应当看到 WindowsSapi。
    /// </summary>
    [TestMethod]
    public async Task Composite_PerRequestBackendOverridesSaved()
    {
        var factory = new ChainSpyFactory(new ScriptedSynth("WindowsSapi", SampleWav()));
        var synth = new CompositeSpeechSynthesizer(
            new FixedSettings(new SpeechOptions { Backend = "Auto" }),
            factory);

        await synth.SynthesizeAsync(
            "到点了",
            new SynthesisOptions(Backend: "WindowsSapi"),
            CancellationToken.None);

        Assert.AreEqual(
            SpeechBackendKind.WindowsSapi,
            factory.LastKind,
            "单次覆盖的后端必须真的用于建链，否则试听换后端也是同一个声音");
    }

    /// <summary>没给覆盖值时仍按已保存的 speech.backend 建链。</summary>
    [TestMethod]
    public async Task Composite_BlankBackendFollowsSaved()
    {
        var factory = new ChainSpyFactory(new ScriptedSynth("Edge", SampleWav()));
        var synth = new CompositeSpeechSynthesizer(
            new FixedSettings(new SpeechOptions { Backend = "WindowsSapi" }),
            factory);

        await synth.SynthesizeAsync("到点了", new SynthesisOptions(), CancellationToken.None);

        Assert.AreEqual(SpeechBackendKind.WindowsSapi, factory.LastKind, "空覆盖必须回落到已保存配置");
    }



    [TestMethod]
    public void Wav_RoundTrip_AndRejectsGarbage()
    {
        var wav = WavPcm.CreatePcm16(16_000, 1, [0, 100, -100]);
        Assert.IsTrue(WavPcm.TryParse(wav, out var parsed));
        Assert.AreEqual(16_000, parsed.SampleRate);
        Assert.AreEqual(6, parsed.DataLength);
        Assert.IsFalse(WavPcm.TryParse([1, 2, 3, 4], out _));
    }

    [TestMethod]
    public void RateMapping_Clamps()
    {
        Assert.AreEqual(175, PlatformSpeechSynthesizer.WordsPerMinute(1));
        Assert.AreEqual(0, PlatformSpeechSynthesizer.SapiRate(1));
        Assert.AreEqual(10, PlatformSpeechSynthesizer.SapiRate(3));
        Assert.AreEqual(-5, PlatformSpeechSynthesizer.SapiRate(0.5));
    }

    [TestMethod]
    public async Task Player_StopAll_CancelsCurrentPlayback()
    {
        var playback = new BlockingPlayback();
        var player = new PlatformAudioPlayer(new NullTranscoder(), playback);
        var playing = player.PlayAsync(SampleWav(), CancellationToken.None);
        await playback.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.IsTrue(player.IsPlaying);
        player.StopAll();

        try
        {
            await playing;
            Assert.Fail("停止后应取消播放");
        }
        catch (OperationCanceledException)
        {
        }

        Assert.IsFalse(player.IsPlaying);
    }

    /// <summary>Windows 上没有转码结果时，MP3 不得进入波形设备。</summary>
    [TestMethod]
    public async Task Player_SkipsMp3_WhenTranscodeFails()
    {
        var playback = new BlockingPlayback();
        var player = new PlatformAudioPlayer(new NullTranscoder(), playback);

        await player.PlayAsync(new SynthesizedAudio(new byte[] { 1, 2, 3, 4 }, AudioFormat.Mp3), CancellationToken.None);

        // 非 Windows 平台把 MP3 直接交给系统播放器，这里只校验 Windows 的跳过行为。
        Assert.AreEqual(OperatingSystem.IsWindows() ? 0 : 1, playback.Calls);
        Assert.IsFalse(player.IsPlaying);
    }

    private static CompositeSpeechSynthesizer Create(
        ISpeechSynthesizer? primary,
        ISpeechSynthesizer? fallback,
        int retryCount,
        Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new(
            new FixedSettings(new SpeechOptions { RetryCount = retryCount }),
            new PairFactory(primary, fallback),
            delay: delay);

    private static SynthesizedAudio SampleWav() =>
        new(WavPcm.CreatePcm16(16_000, 1, [0, 1000, 0, -1000]), AudioFormat.WavPcm16);

    private sealed class FixedSettings(SpeechOptions speech) : IAppSettings
    {
        public AppOptions Current { get; } = new() { Speech = speech };
        public Task SaveAsync(AppOptions options, CancellationToken ct) => Task.CompletedTask;
        public AppOptions Reload() => Current;
        public event EventHandler<AppOptions>? Changed { add { } remove { } }
    }

    private sealed class PairFactory(ISpeechSynthesizer? primary, ISpeechSynthesizer? fallback) : ISpeechBackendFactory
    {
        public ISpeechSynthesizer? Primary { get; } = primary;
        public ISpeechSynthesizer? CreatePrimary(SpeechBackendKind kind, SpeechOptions speech) => Primary;
        public ISpeechSynthesizer? CreateFallback(SpeechBackendKind kind, SpeechOptions speech) => fallback;
    }

    /// <summary>记录建链时收到的后端种类，用来验证单次覆盖真的生效。</summary>
    private sealed class ChainSpyFactory(ISpeechSynthesizer synth) : ISpeechBackendFactory
    {
        public SpeechBackendKind? LastKind { get; private set; }

        public ISpeechSynthesizer? CreatePrimary(SpeechBackendKind kind, SpeechOptions speech)
        {
            LastKind = kind;
            return synth;
        }

        public ISpeechSynthesizer? CreateFallback(SpeechBackendKind kind, SpeechOptions speech) => null;

        public IReadOnlyList<ISpeechSynthesizer> CreateChain(SpeechBackendKind kind, SpeechOptions speech)
        {
            LastKind = kind;
            return [synth];
        }
    }

    private sealed class ScriptedSynth : ISpeechSynthesizer
    {
        private readonly SynthesizedAudio?[] _results;
        private int _index;

        public ScriptedSynth(string name, params SynthesizedAudio?[] results)
        {
            ActiveBackend = name;
            _results = results.Length == 0 ? [null] : results;
        }

        public int Calls { get; private set; }
        public string ActiveBackend { get; }

        public Task<SynthesizedAudio?> SynthesizeAsync(string text, SynthesisOptions options, CancellationToken cancellationToken)
        {
            Calls++;
            var result = _results[Math.Min(_index, _results.Length - 1)];
            _index++;
            return Task.FromResult(result);
        }
    }

    private sealed class ThrowingSynth : ISpeechSynthesizer
    {
        public string ActiveBackend => "Boom";

        public Task<SynthesizedAudio?> SynthesizeAsync(string text, SynthesisOptions options, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("合成失败");
    }

    private sealed class BlockingPlayback : IWavePlayback
    {
        public int Calls { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task PlayAsync(ReadOnlyMemory<byte> wav, CancellationToken cancellationToken)
        {
            Calls++;
            Started.TrySetResult();
            return Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    /// <summary>测试用转码器：永远失败，用于校验降级路径。</summary>
    private sealed class NullTranscoder : IMp3ToWavTranscoder
    {
        public Task<byte[]?> TranscodeAsync(ReadOnlyMemory<byte> mp3, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]?>(null);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public byte[] Body { get; set; } = [];
        public string? MediaType { get; set; }
        public string? SeenBody { get; private set; }
        public string? SeenPath { get; private set; }
        public string? SeenAuthorization { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            SeenPath = request.RequestUri?.AbsolutePath;
            SeenAuthorization = request.Headers.Authorization?.ToString();
            SeenBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            var response = new HttpResponseMessage(Status)
            {
                Content = new ByteArrayContent(Body),
            };
            if (MediaType is not null)
                response.Content.Headers.ContentType = new MediaTypeHeaderValue(MediaType);
            return response;
        }
    }
}
