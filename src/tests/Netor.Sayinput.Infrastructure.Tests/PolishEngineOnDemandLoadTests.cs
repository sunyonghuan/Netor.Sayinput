using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Inference;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 整理引擎必须在宿主未加载时自己按需加载一次。
/// <para>
/// 回归背景：<c>asr.warmupOnStart</c> 与「供应商不可用回落」变成用户可关的开关之后，
/// 「宿主一直未加载就来了整理请求」从异常路径变成了正常路径。以前 <c>PolishAsync</c>
/// 直接调 <c>InvokeAsync</c>，宿主未就绪就抛「进程内模型还没加载」，
/// 被上层收成「整理失败，已保留原文」——用户看到的是永久失败，且看不出原因。
/// </para>
/// </summary>
[TestClass]
public sealed class PolishEngineOnDemandLoadTests
{
    private string _root = string.Empty;
    private string _loraDirectory = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "sayinput-polish-" + Guid.NewGuid().ToString("N"));
        _loraDirectory = Path.Combine(_root, "models", "polish_lora");
        Directory.CreateDirectory(_loraDirectory);
        File.WriteAllText(Path.Combine(_loraDirectory, "basic_prompt.txt"), "把人话整理成书面语。");
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    public async Task 进程内整理在宿主未加载时自己加载一次而不是直接失败()
    {
        var host = new CountingHost();
        var engine = new InProcessPolishEngine(
            host,
            new PolishOptions { LoraDir = "polish_lora" },
            new PathResolver(_root, _root),
            NullLogger<InProcessPolishEngine>.Instance);

        Assert.IsFalse(engine.IsAvailable, "前置条件：宿主未加载");

        var result = await engine.PolishAsync("这是一段足够长的口语原文，需要整理成书面语。", PolishMode.Light, CancellationToken.None);

        Assert.AreEqual(1, host.Loads, "整理必须自己把宿主叫起来");
        Assert.AreEqual(1, host.Invocations, "加载之后才应该真正推理");
        Assert.IsTrue(engine.IsAvailable, "推理完成后宿主应处于就绪态");
        Assert.IsTrue(result.Text.Length > 0);
    }

    [TestMethod]
    public async Task 进程内整理在宿主已就绪时不重复加载()
    {
        var host = new CountingHost { State = EngineState.Ready };
        var engine = new InProcessPolishEngine(
            host,
            new PolishOptions { LoraDir = "polish_lora" },
            new PathResolver(_root, _root),
            NullLogger<InProcessPolishEngine>.Instance);

        await engine.PolishAsync("这是一段足够长的口语原文，需要整理成书面语。", PolishMode.Light, CancellationToken.None);

        Assert.AreEqual(0, host.Loads, "已就绪就不该再走加载");
        Assert.AreEqual(1, host.Invocations);
    }

    [TestMethod]
    public async Task 短输入守卫优先于加载不在模型上浪费一次加载()
    {
        var host = new CountingHost();
        var engine = new InProcessPolishEngine(
            host,
            new PolishOptions { LoraDir = "polish_lora" },
            new PathResolver(_root, _root),
            NullLogger<InProcessPolishEngine>.Instance);

        var result = await engine.PolishAsync("嗯", PolishMode.Light, CancellationToken.None);

        Assert.AreEqual("嗯", result.Text, "短输入原样返回");
        Assert.AreEqual(0, host.Loads, "被守卫拦下的输入不该触发模型加载");
        Assert.AreEqual(0, host.Invocations);
    }

    /// <summary>记录加载次数的宿主。未加载时 InvokeAsync 按真实宿主的行为抛异常。</summary>
    private sealed class CountingHost : IInferenceHost
    {
        public ComputeBackend? ActiveBackend => null;

        public string ActiveDetail => string.Empty;

        public event EventHandler? BackendChanged
        {
            add { }
            remove { }
        }

        public EngineState State { get; set; } = EngineState.Unloaded;

        public int Loads { get; private set; }

        public int Invocations { get; private set; }

        public Task LoadAsync(CancellationToken ct)
        {
            Loads++;
            State = EngineState.Ready;
            return Task.CompletedTask;
        }

        public Task UnloadAsync(CancellationToken ct)
        {
            State = EngineState.Unloaded;
            return Task.CompletedTask;
        }

        public Task<HostedInferenceResult> InvokeAsync(InferenceRequest request, CancellationToken ct)
        {
            if (State != EngineState.Ready)
            {
                throw new AsrInferenceException("进程内模型还没加载。");
            }

            Invocations++;
            return Task.FromResult(new HostedInferenceResult("整理后的文本。", null, 1));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
