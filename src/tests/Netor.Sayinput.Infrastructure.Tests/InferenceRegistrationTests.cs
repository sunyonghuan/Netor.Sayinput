using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Composition;
using Netor.Sayinput.Infrastructure.Inference;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// asr.engine × polish.engine 二维注册（04 线上整理方案 §6.1）。
/// 四种组合都必须能解析出 <see cref="IAsrEngine"/> 与 <see cref="IPolishEngine"/>，且整理引擎实现正确。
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
