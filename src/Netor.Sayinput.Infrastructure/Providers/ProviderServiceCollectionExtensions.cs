using Microsoft.Extensions.DependencyInjection;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// 语音供应商适配的 DI 注册（02 M17）。只在 <c>CompositionRoot</c> 调用。
/// 本扩展只注册 Infrastructure 侧实现与 Domain 内的纯逻辑，不引用 Application。
/// 全部依赖走「接口 → 实现」类型注册，容器自行构造，不使用服务定位（AT-06）。
/// </summary>
public static class ProviderServiceCollectionExtensions
{
    /// <summary>
    /// 注册 manifest 读取、校验器、配置存储、帧客户端与 CLI 运行器。
    /// <paramref name="paths"/> 由组合根按发布目录与用户数据目录构造一次。
    /// </summary>
    public static IServiceCollection AddSayinputProviders(
        this IServiceCollection services,
        ProviderPaths paths)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(paths);

        services.AddSingleton(paths);
        services.AddSingleton<IManifestSource>(new ManifestReader(paths.SpeechsRoot));
        services.AddSingleton<ManifestValidator>();
        services.AddSingleton<IProviderConfigStore, ProviderConfigStore>();
        services.AddSingleton<ISpeechStreamClient, StdioSpeechStreamClient>();
        services.AddSingleton<IProviderCliRunner, ProviderCliRunner>();

        return services;
    }
}
