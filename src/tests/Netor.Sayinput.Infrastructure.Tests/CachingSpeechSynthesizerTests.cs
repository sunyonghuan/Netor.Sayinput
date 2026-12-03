using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Speech;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 提示音磁盘缓存（策划 03）。回归背景：设置页试听用的是未保存的语速草稿，
/// 如果试听也写缓存，用户把语速拖到 1.8 听一遍，就会把 1.8 版本的「我来了」写进磁盘，
/// 之后的正式播报和预加载都会命中这个错误版本。
/// </summary>
[TestClass]
public sealed class CachingSpeechSynthesizerTests
{
    private string _directory = "";

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sayinput-tts-cache-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [TestMethod]
    public async Task 缓存开启时同文本只合成一次()
    {
        var inner = new CountingSynth();
        var synth = Create(inner);

        await synth.SynthesizeAsync("我来了", new SynthesisOptions(), CancellationToken.None);
        await synth.SynthesizeAsync("我来了", new SynthesisOptions(), CancellationToken.None);

        Assert.AreEqual(1, inner.Calls, "第二次应直接命中磁盘缓存");
    }

    /// <summary>这是本次改动的关键：试听必须既不读也不写磁盘缓存。</summary>
    [TestMethod]
    public async Task 缓存关闭时不读写磁盘()
    {
        var inner = new CountingSynth();
        var synth = Create(inner);

        await synth.SynthesizeAsync("我来了", new SynthesisOptions(Cache: false), CancellationToken.None);
        await synth.SynthesizeAsync("我来了", new SynthesisOptions(Cache: false), CancellationToken.None);

        Assert.AreEqual(2, inner.Calls, "Cache=false 时每次都应重新调合成器");
        Assert.AreEqual(0, Directory.GetFiles(_directory, "*.wav").Length, "Cache=false 不得写盘");
    }

    /// <summary>试听不该污染正式播报的缓存：先试听 1.8 语速，再用 1.0 正式播报必须重新合成。</summary>
    [TestMethod]
    public async Task 试听写的缓存不会污染正式播报()
    {
        var inner = new CountingSynth();
        var synth = Create(inner);

        await synth.SynthesizeAsync("我来了", new SynthesisOptions(Rate: 1.8, Cache: false), CancellationToken.None);
        await synth.SynthesizeAsync("我来了", new SynthesisOptions(Rate: 1.0), CancellationToken.None);

        Assert.AreEqual(2, inner.Calls, "正式播报不能命中试听留下的音频");
    }

    /// <summary>反过来也要成立：正式播报缓存过的文本，试听仍要按草稿语速重新合成。</summary>
    [TestMethod]
    public async Task 正式播报的缓存不会被试听命中()
    {
        var inner = new CountingSynth();
        var synth = Create(inner);

        await synth.SynthesizeAsync("我来了", new SynthesisOptions(Rate: 1.0), CancellationToken.None);
        await synth.SynthesizeAsync("我来了", new SynthesisOptions(Rate: 1.8, Cache: false), CancellationToken.None);

        Assert.AreEqual(2, inner.Calls, "试听必须重新按草稿语速合成");
    }

    [TestMethod]
    public async Task 语速不同视为不同缓存()
    {
        var inner = new CountingSynth();
        var synth = Create(inner);

        await synth.SynthesizeAsync("我来了", new SynthesisOptions(Rate: 1.0), CancellationToken.None);
        await synth.SynthesizeAsync("我来了", new SynthesisOptions(Rate: 1.5), CancellationToken.None);

        Assert.AreEqual(2, inner.Calls, "换语速必须重新合成");
    }

    /// <summary>
    /// 回归：单次覆盖的后端同样要进缓存键。
    /// 否则用户把合成后端从 Edge 切到 Windows SAPI，仍会命中 Edge 写下的音频，听起来“换了没效果”。
    /// </summary>
    [TestMethod]
    public async Task 单次覆盖的后端不同也算不同缓存()
    {
        var inner = new CountingSynth();
        var synth = Create(inner);

        await synth.SynthesizeAsync("我来了", new SynthesisOptions(), CancellationToken.None);
        await synth.SynthesizeAsync("我来了", new SynthesisOptions(Backend: "WindowsSapi"), CancellationToken.None);

        Assert.AreEqual(2, inner.Calls, "切到别的后端必须重新合成，不能命中旧后端的缓存");
    }

    /// <summary>反过来也要成立：先试听 WindowsSapi，再正式播报（后端仍是配置里的 Edge）必须重新合成。</summary>
    [TestMethod]
    public async Task 试听里换的后端不会污染正式播报()
    {
        var inner = new CountingSynth();
        var synth = Create(inner);

        await synth.SynthesizeAsync("我来了", new SynthesisOptions(Backend: "WindowsSapi"), CancellationToken.None);
        await synth.SynthesizeAsync("我来了", new SynthesisOptions(), CancellationToken.None);

        Assert.AreEqual(2, inner.Calls, "正式播报不能命中试听时用别的后端合成的音频");
    }

    [TestMethod]
    public async Task 合成失败不写缓存且不抛异常()
    {
        var inner = new CountingSynth { ReturnNull = true };
        var synth = Create(inner);

        var audio = await synth.SynthesizeAsync("我来了", new SynthesisOptions(), CancellationToken.None);

        Assert.IsNull(audio);
        Assert.AreEqual(0, Directory.GetFiles(_directory, "*.wav").Length);
    }

    private CachingSpeechSynthesizer Create(ISpeechSynthesizer inner) =>
        new(
            inner,
            new NullTranscoder(),
            () => new SpeechOptions(),
            _directory,
            () => SpeechBackendKind.Edge);

    private sealed class CountingSynth : ISpeechSynthesizer
    {
        public bool ReturnNull { get; init; }

        public int Calls { get; private set; }

        public string ActiveBackend => "Fake";

        public Task<SynthesizedAudio?> SynthesizeAsync(
            string text,
            SynthesisOptions options,
            CancellationToken cancellationToken)
        {
            Calls++;
            if (ReturnNull)
            {
                return Task.FromResult<SynthesizedAudio?>(null);
            }

            return Task.FromResult<SynthesizedAudio?>(
                new(WavPcm.CreatePcm16(16_000, 1, [0, 1000, 0, -1000]), AudioFormat.WavPcm16));
        }
    }

    private sealed class NullTranscoder : IMp3ToWavTranscoder
    {
        public Task<byte[]?> TranscodeAsync(ReadOnlyMemory<byte> mp3, CancellationToken cancellationToken) =>
            Task.FromResult<byte[]?>(null);
    }
}
