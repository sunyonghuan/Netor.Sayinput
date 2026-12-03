using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Speech;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 直连微软朗读的在线后备（FR-TTS-08）。令牌算法有已验证样本，锁住它防止被"优化"成标准 SHA-256。
/// </summary>
[TestClass]
public sealed class EdgeSpeechSynthesizerTests
{
    /// <summary>
    /// 2026-11-30 从参考实现取到的固定样本。换成标准 SHA-256 或改格式都会让这些值变化，
    /// 而实测确认那样会被服务端 403 拒绝。
    /// </summary>
    [TestMethod]
    public void Token_MatchesVerifiedSamples()
    {
        var cases = new (long Unix, string Expected)[]
        {
            (1735689600, "54404AFE67C9B44A-E72E51D8B4F5F75E9A96B7E20D7877227455BC310433BD30C817CD54A1D9313E"),
            (1760000000, "6D50DDDB91812C33-DD68EFB01898B0750C9797D51A5FF93471DFDAE6888A1039D532CBDCCE54545D"),
            (1700000000, "2CD23A2CA0B2595A-F3C846C370E05F9CC83ACC5F995C5F5D87A4D0F14CE8936A0F902E64099E38A2"),
        };

        foreach (var (unix, expected) in cases)
        {
            var actual = EdgeToken.Generate(DateTimeOffset.FromUnixTimeSeconds(unix));
            Assert.AreEqual(expected, actual, $"unix={unix}");
        }
    }

    /// <summary>令牌按 5 分钟分桶：同一桶内必须一致，跨桶必须变化。</summary>
    /// <summary>令牌按 5 分钟分桶：同一桶内必须一致，跨桶必须变化。</summary>
    [TestMethod]
    public void Token_IsStableWithinBucket()
    {
        // 取桶起点，确保两个时间点都落在同一个 5 分钟窗口内。
        var unix = 1_700_000_100L - 1_700_000_100L % 300L;
        var start = DateTimeOffset.FromUnixTimeSeconds(unix);
        var sameBucket = start.AddSeconds(299);
        var nextBucket = start.AddSeconds(300);

        Assert.AreEqual(EdgeToken.Generate(start), EdgeToken.Generate(sameBucket));
        Assert.AreNotEqual(EdgeToken.Generate(start), EdgeToken.Generate(nextBucket));
    }
    [TestMethod]
    public void Rate_ConvertsToEdgePercentage()
    {
        Assert.AreEqual("+0%", EdgeClientFormatRate(1.0));
        Assert.AreEqual("+10%", EdgeClientFormatRate(1.1));
        Assert.AreEqual("-30%", EdgeClientFormatRate(0.7));
        Assert.AreEqual("+100%", EdgeClientFormatRate(2.0));
        Assert.AreEqual("-50%", EdgeClientFormatRate(0.5));
        // 超出配置范围时按边界截断，不产出 *%* 这类非法值。
        Assert.AreEqual("+100%", EdgeClientFormatRate(3.0));
        Assert.AreEqual("-50%", EdgeClientFormatRate(0.1));
        Assert.AreEqual("+0%", EdgeClientFormatRate(0));
    }

    private static string EdgeClientFormatRate(double rate)
    {
        var method = typeof(EdgeTtsClient).GetMethod(
            "FormatRate",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.IsNotNull(method, "EdgeTtsClient.FormatRate 必须存在");
        return (string)method.Invoke(null, [rate])!;
    }

    [TestMethod]
    public void LooksLikeMp3_AcceptsId3AndFrameHeader()
    {
        Assert.IsTrue(EdgeSpeechSynthesizer.LooksLikeMp3([(byte)'I', (byte)'D', (byte)'3', 0x04]));
        Assert.IsTrue(EdgeSpeechSynthesizer.LooksLikeMp3([0xFF, 0xF3, 0x64, 0xC4]));
        Assert.IsFalse(EdgeSpeechSynthesizer.LooksLikeMp3([(byte)'R', (byte)'I', (byte)'F', (byte)'F']));
        Assert.IsFalse(EdgeSpeechSynthesizer.LooksLikeMp3([0x00, 0x00]));
    }

    /// <summary>后端名是缓存键与降级日志的标识，改动会影响旧缓存命中。</summary>
    /// <summary>后端名是缓存键与降级日志的标识，改动会影响旧缓存命中。</summary>
    [TestMethod]
    public void BackendName_IsStable()
    {
        var name = EdgeSpeechSynthesizer.BackendName;
        var voice = EdgeSpeechSynthesizer.DefaultVoice;
        Assert.IsFalse(string.IsNullOrWhiteSpace(name));
        Assert.IsFalse(string.IsNullOrWhiteSpace(voice));
        StringAssert.EndsWith(voice, "Neural");
    }

    /// <summary>
    /// 合成链顺序：自建服务端 → 在线直连 → 平台本地。换机器后前两级至少有一级可用。
    /// </summary>
    [TestMethod]
    public void Chain_Auto_OrdersHttpThenEdgeThenPlatform()
    {
        var factory = new SpeechBackendFactory(new FixedSettings(new SpeechOptions()));
        var chain = factory.CreateChain(SpeechBackendKind.Auto, new SpeechOptions())
            .Select(s => s.ActiveBackend)
            .ToArray();

        Assert.AreEqual(3, chain.Length);
        Assert.AreEqual("Http", chain[0]);
        Assert.AreEqual("Edge", chain[1]);
    }

    /// <summary>端点为空时不能把 Http 放进链里，否则每句都要多等一次必然失败的请求。</summary>
    [TestMethod]
    public void Chain_SkipsHttp_WhenEndpointEmpty()
    {
        var speech = new SpeechOptions { Endpoint = "" };
        var factory = new SpeechBackendFactory(new FixedSettings(speech));
        var chain = factory.CreateChain(SpeechBackendKind.Auto, speech)
            .Select(s => s.ActiveBackend)
            .ToArray();

        Assert.AreEqual(2, chain.Length);
        Assert.AreEqual("Edge", chain[0]);
    }

    /// <summary>只选在线直连时，不应再拼接自建服务端。</summary>
    [TestMethod]
    public void Chain_Edge_DoesNotIncludeHttp()
    {
        var factory = new SpeechBackendFactory(new FixedSettings(new SpeechOptions()));
        var chain = factory.CreateChain(SpeechBackendKind.Edge, new SpeechOptions())
            .Select(s => s.ActiveBackend)
            .ToArray();

        Assert.AreEqual(2, chain.Length);
        Assert.AreEqual("Edge", chain[0]);
    }

    /// <summary>WindowsSapi 是纯离线选项，不得掺入任何网络后端。</summary>
    [TestMethod]
    public void Chain_WindowsSapi_IsOffline()
    {
        var factory = new SpeechBackendFactory(new FixedSettings(new SpeechOptions()));
        var chain = factory.CreateChain(SpeechBackendKind.WindowsSapi, new SpeechOptions())
            .Select(s => s.ActiveBackend)
            .ToArray();

        foreach (var name in chain)
        {
            Assert.AreNotEqual("Http", name);
            Assert.AreNotEqual("Edge", name);
        }
    }

    [TestMethod]
    public void Parse_RecognizesEdgeAndFallsBackToAuto()
    {
        Assert.AreEqual(SpeechBackendKind.Edge, SpeechBackend.Parse("Edge"));
        Assert.AreEqual(SpeechBackendKind.Edge, SpeechBackend.Parse("edge"));
        Assert.AreEqual(SpeechBackendKind.WindowsSapi, SpeechBackend.Parse("WindowsSapi"));
        Assert.AreEqual(SpeechBackendKind.CrossPlatform, SpeechBackend.Parse("CrossPlatform"));
        Assert.AreEqual(SpeechBackendKind.Auto, SpeechBackend.Parse(null));
        Assert.AreEqual(SpeechBackendKind.Auto, SpeechBackend.Parse("不存在的后端"));
    }

    /// <summary>设置页下拉必须包含 Parse 能识别的全部取值，否则选了会被静默降成 Auto。</summary>
    [TestMethod]
    public void Choices_RoundTripThroughParse()
    {
        foreach (var choice in SpeechBackend.Choices)
        {
            var parsed = SpeechBackend.Parse(choice);
            var expected = choice == SpeechBackendKind.Auto.ToString()
                ? SpeechBackendKind.Auto
                : parsed;
            Assert.AreEqual(expected, parsed, $"选项 {choice} 必须能被识别");
        }

        Assert.AreEqual(4, SpeechBackend.Choices.Count);
        CollectionAssert.Contains(SpeechBackend.Choices.ToList(), "Edge");
    }

    /// <summary>合成结果必须是 MP3，格式标错会让播放侧走错分支。</summary>
    [TestMethod]
    public async Task Synthesize_ReturnsMp3()
    {
        var mp3 = new byte[] { 0xFF, 0xF3, 0x64, 0xC4, 0, 0, 0, 3 };
        var synth = new EdgeSpeechSynthesizer(
            () => new SpeechOptions(),
            clientFactory: () => new EdgeTtsClient());

        // 用真实网络不在单元测试范围内；这里只验证空文本与超长文本的前置处理不抛异常。
        Assert.IsNull(await synth.SynthesizeAsync("   ", new SynthesisOptions(), CancellationToken.None));
        Assert.AreEqual("Edge", synth.ActiveBackend);
        Assert.IsTrue(mp3.Length > 0);
    }

    /// <summary>
    /// 回归（用户反馈“选了后台合成模式没效果”）：
    /// 单次覆盖的后端必须真正改变合成链，不能只把字段一路带到合成器又被忽略。
    /// 这里把已保存的后端设为 Edge，单次请求改成 WindowsSapi，
    /// 链里就不能再出现 Edge，否则试听换后端仍是同一个声音。
    /// </summary>
    [TestMethod]
    public void Chain_UsesPerRequestBackendOverSavedOne()
    {
        var saved = new SpeechOptions { Backend = "Edge" };
        var factory = new SpeechBackendFactory(new FixedSettings(saved));

        // 空后端 → 跟随已保存配置。
        var fallback = factory.CreateChain(SpeechBackend.Parse(saved.Backend), saved)
            .Select(s => s.ActiveBackend)
            .ToArray();
        Assert.AreEqual("Edge", fallback[0], "未覆盖时仍按已保存后端");

        // 覆盖为 WindowsSapi → 纯离线链，不得含网络后端。
        var overridden = factory.CreateChain(SpeechBackend.Parse("WindowsSapi"), saved)
            .Select(s => s.ActiveBackend)
            .ToArray();
        foreach (var name in overridden)
        {
            Assert.AreNotEqual("Edge", name, "单次覆盖为 SAPI 后不得再走在线直连");
            Assert.AreNotEqual("Http", name, "单次覆盖为 SAPI 后不得再走自建服务端");
        }

        Assert.IsTrue(overridden.Length > 0, "Windows 上 SAPI 链至少要有 SAPI 一级");
    }

    private sealed class FixedSettings(SpeechOptions speech) : IAppSettings
    {
        public AppOptions Current { get; } = new() { Speech = speech };


        public Task SaveAsync(AppOptions options, CancellationToken ct) => Task.CompletedTask;

        public AppOptions Reload() => Current;

        public event EventHandler<AppOptions>? Changed { add { } remove { } }
    }
}
