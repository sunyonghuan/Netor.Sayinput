using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Composition;
using Netor.Sayinput.Infrastructure.Inference;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// <summary>
/// asr.engine × polish.engine 二维注册（04 线上整理方案 §6.1）与进程内宿主门控（0.2.1 模式与引擎）。
/// 四种组合都必须能解析出 <see cref="IAsrEngine"/> 与 <see cref="IPolishEngine"/>，且整理引擎实现正确；
/// 纯线上（needsHost=false）时容器里不得有 <see cref="IInferenceHost"/> 与 <see cref="InProcessInferencePair"/>。
/// 注册本身不加载模型、不发网络请求，所以可以在这层直接测。
/// </summary>
[TestClass]
public sealed class InferenceRegistrationTests
{
    [TestMethod]
    public async Task InProcessAsr_LocalPolish_ResolvesInProcessEngine()
    {
        // 容器内有只实现 IAsyncDisposable 的单例（进程内宿主、线上传输层），必须 await using。
        await using var provider = Build(new AppOptions());
        Assert.IsInstanceOfType<InProcessPolishEngine>(provider.GetRequiredService<IPolishEngine>());
        Assert.IsInstanceOfType<InProcessAsrEngine>(provider.GetRequiredService<IAsrEngine>());
        Assert.IsNotNull(provider.GetService<IInferenceHost>());
    }

    [TestMethod]
    public async Task InProcessAsr_OnlinePolish_ResolvesOnlineEngineAndKeepsHost()
    {
        await using var provider = Build(new AppOptions { Polish = new PolishOptions { Engine = PolishEngineKind.Online } });
        Assert.IsInstanceOfType<OnlinePolishEngine>(provider.GetRequiredService<IPolishEngine>());
        Assert.IsInstanceOfType<InProcessAsrEngine>(provider.GetRequiredService<IAsrEngine>());

        // 转写仍走进程内宿主，切线上整理不能把宿主一起关掉。
        Assert.IsNotNull(provider.GetService<IInferenceHost>());
    }

    [TestMethod]
    public async Task HttpAsr_LocalPolish_ResolvesHttpPairEngine()
    {
        await using var provider = Build(new AppOptions { Asr = new AsrOptions { Engine = AsrEngineKind.Http } });
        Assert.IsInstanceOfType<HttpPolishEngine>(provider.GetRequiredService<IPolishEngine>());
        Assert.IsInstanceOfType<HttpAsrEngine>(provider.GetRequiredService<IAsrEngine>());
        Assert.IsNull(provider.GetService<IInferenceHost>());
    }

    [TestMethod]
    public async Task HttpAsr_OnlinePolish_ResolvesOnlineEngineWithoutHost()
    {
        await using var provider = Build(new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.Http },
            Polish = new PolishOptions { Engine = PolishEngineKind.Online },
        });
        Assert.IsInstanceOfType<OnlinePolishEngine>(provider.GetRequiredService<IPolishEngine>());
        Assert.IsInstanceOfType<HttpAsrEngine>(provider.GetRequiredService<IAsrEngine>());
        Assert.IsNull(provider.GetService<IInferenceHost>());
    }

    [TestMethod]
    public async Task OnlinePolish_IsRegisteredAsSingleton()
    {
        await using var provider = Build(new AppOptions { Polish = new PolishOptions { Engine = PolishEngineKind.Online } });
        Assert.AreSame(provider.GetRequiredService<IPolishEngine>(), provider.GetRequiredService<IPolishEngine>());
    }

    [TestMethod]
    public async Task OnlineModelCatalog_IsRegisteredEvenOnLocalPolish()
    {
        // 设置页切到线上后要立刻能拉模型列表，所以模型目录必须与当前 polish.engine 无关。
        await using var provider = Build(new AppOptions());
        Assert.IsNotNull(provider.GetService<IOnlineModelCatalog>());
    }

    [TestMethod]
    public async Task OnlineModelCatalog_IsSingleton()
    {
        await using var provider = Build(new AppOptions());
        Assert.AreSame(
            provider.GetRequiredService<IOnlineModelCatalog>(),
            provider.GetRequiredService<IOnlineModelCatalog>());
    }

    [TestMethod]
    public async Task Provider_FallbackDisabled_HasNoLocalEngineToFallBackTo()
    {
        // 关掉回落就不能把本地大模型当兵底：构造出来的引擎没有 fallback，
        // 供应商不可用时直接报错，而不是悄悄把 1.4GB 权重加载进显存。
        await using var provider = Infer(options: new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.Provider, AllowLocalFallback = false },
        });

        var engine = Assert.IsInstanceOfType<ProviderAsrEngine>(provider.GetRequiredService<IAsrEngine>());
        Assert.IsFalse(engine.HasFallback, "关掉回落时不得挂进程内兵底引擎");

        await Assert.ThrowsExactlyAsync<AsrLoadException>(
            () => engine.WarmupAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task Provider_FallbackEnabled_KeepsLocalEngineAsFallback()
    {
        // 默认仍允许回落：供应商一时连不上时用户还要能说话。
        await using var provider = Infer(options: new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.Provider },
        });

        var engine = Assert.IsInstanceOfType<ProviderAsrEngine>(provider.GetRequiredService<IAsrEngine>());
        Assert.IsTrue(engine.HasFallback, "默认应保留进程内兵底");
    }

    [TestMethod]
    public async Task ProviderAsr_OnlinePolish_NoFallback_RegistersNoHost()
    {
        // 纯线上三件套：供应商转写 + 线上整理 + 关掉本地回落。
        // 容器里不该存在进程内推理对与宿主，避免纯线上用户白付显存。
        await using var provider = Infer(new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.Provider, AllowLocalFallback = false },
            Polish = new PolishOptions { Engine = PolishEngineKind.Online },
        });

        Assert.IsNull(provider.GetService<IInferenceHost>());
        Assert.IsNull(provider.GetService<InProcessInferencePair>());
        Assert.IsInstanceOfType<OnlinePolishEngine>(provider.GetRequiredService<IPolishEngine>());
        var engine = Assert.IsInstanceOfType<ProviderAsrEngine>(provider.GetRequiredService<IAsrEngine>());
        Assert.IsFalse(engine.HasFallback);
    }

    [TestMethod]
    public async Task ProviderAsr_OnlinePolish_WithFallback_RegistersHostWithoutLoading()
    {
        // 回落要能用，宿主要注册；但注册不得加载权重：构造后 State 必须仍是 Unloaded。
        await using var provider = Infer(new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.Provider, AllowLocalFallback = true },
            Polish = new PolishOptions { Engine = PolishEngineKind.Online },
        });

        var host = provider.GetService<IInferenceHost>();
        Assert.IsNotNull(host);
        Assert.AreEqual(EngineState.Unloaded, host.State);
    }

    [TestMethod]
    public async Task HttpAsr_LocalPolish_StillHasNoPair()
    {
        // Http 分支自带整理实现，判据对它返回 true 也不得据此注册 pair。
        await using var provider = Build(new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.Http },
            Polish = new PolishOptions { Engine = PolishEngineKind.Local },
        });

        Assert.IsNull(provider.GetService<InProcessInferencePair>());
        Assert.IsNull(provider.GetService<IInferenceHost>());
        Assert.IsInstanceOfType<HttpPolishEngine>(provider.GetRequiredService<IPolishEngine>());
    }


    /// <summary>带供应商桩的容器；不带桩时 Provider 引擎无法解析。</summary>
    private static ServiceProvider Infer(AppOptions options) => InferenceRegistration.Build(options);

    private static ServiceProvider Build(AppOptions options)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(options);
        services.AddSingleton<IAppSettings>(_ => new FixedSettings(options));
        services.AddSingleton(_ => new PathResolver(Path.GetTempPath(), Path.GetTempPath()));
        services.AddSayinputInference(options);
        return services.BuildServiceProvider();
    }

    private sealed class FixedSettings(AppOptions current) : IAppSettings
    {
        public AppOptions Current { get; } = current;

        public Task SaveAsync(AppOptions options, CancellationToken ct) => Task.CompletedTask;

        public AppOptions Reload() => Current;

        public event EventHandler<AppOptions>? Changed { add { } remove { } }
    }
}
