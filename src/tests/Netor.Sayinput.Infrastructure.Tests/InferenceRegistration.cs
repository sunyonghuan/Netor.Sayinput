using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Domain.Speech;
using Netor.Sayinput.Infrastructure.Composition;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 给组合根测试共用的小工具。注册层不加载模型、不发网络请求，所以可以在这里直接解析。
/// </summary>
internal static class InferenceRegistration
{
    /// <summary>最小可解析的供应商与子进程桩，避免测试为 provider 插件准备真实清单。</summary>
    public static ServiceProvider Build(AppOptions options)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.ClearProviders());
        services.AddSingleton(options);
        services.AddSingleton<IAppSettings>(_ => new FixedSettings(options));
        services.AddSingleton(_ => new PathResolver(Path.GetTempPath(), Path.GetTempPath()));
        services.AddSingleton<IProviderRegistry>(_ => new StubRegistry());
        services.AddSingleton<ISpeechStreamClient>(_ => new StubStream());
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

    /// <summary>没有任何供应商：Active 恒为 null，正好覆盖「供应商未选用」这条路径。</summary>
    private sealed class StubRegistry : IProviderRegistry
    {
        public IReadOnlyList<RegisteredProvider> Scan() => [];

        public IReadOnlyList<RegisteredProvider> Providers => [];

        public ProviderDescriptor? Active(ProviderSlot slot) => null;

        public void SetActive(ProviderSlot slot, string? providerId)
        {
        }
    }

    private sealed class StubStream : ISpeechStreamClient
    {
        public ProcessState State => ProcessState.Stopped;

        public string? StatusMessage => null;

        public Task StartAsync(ProviderDescriptor provider, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public IAsyncEnumerable<SpeechStreamEvent> StreamAsync(
            SpeechSessionOptions options,
            IAsyncEnumerable<ReadOnlyMemory<byte>> audio,
            CancellationToken cancellationToken) =>
            Empty();

        private static async IAsyncEnumerable<SpeechStreamEvent> Empty()
        {
            await Task.CompletedTask;
            yield break;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
