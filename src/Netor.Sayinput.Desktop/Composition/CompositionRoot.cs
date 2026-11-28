using Microsoft.Extensions.DependencyInjection;
using Netor.Sayinput.Application.Injection;
using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Composition;
using Netor.Sayinput.Infrastructure.Logging;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Composition;

/// <summary>
/// 唯一的依赖注入组合根（02 §5.2）。把 Domain 接口绑定到 Infrastructure 实现，
/// 装配日志与配置，并以 ValidateOnBuild / ValidateScopes 校验注册完整性。
/// 音频、进程内推理宿主与 HTTP 引擎留待对应阶段注册。HTTP 代码已在，但默认引擎是进程内，启动时不拉起 llama-server。
/// </summary>
public static class CompositionRoot
{
    /// <summary>
    /// 构建服务容器。
    /// </summary>
    /// <param name="options">已加载并迁移完成的强类型配置。</param>
    /// <param name="installDirectory">安装目录（只读资源基准，07 §1.1）。</param>
    /// <param name="userDataDirectory">用户数据目录（可写数据基准，07 §1.2）。</param>
    public static IServiceProvider Build(
        AppOptions options,
        string installDirectory,
        string userDataDirectory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(installDirectory);
        ArgumentNullException.ThrowIfNull(userDataDirectory);

        var services = new ServiceCollection();

        // 配置本身作为单例注入。
        services.AddSingleton(options);

        // 日志：按 07 §6 文件日志落地到用户数据目录。
        var logDirectory = ResolveLogDirectory(options, installDirectory, userDataDirectory);
        services.AddLogging(b => b.AddSayinputFileLogger(logDirectory));

        // 基础设施已落地组件。
        services.AddSayinputInfrastructure(installDirectory, userDataDirectory);
        services.AddSingleton<TextInjectionCoordinator>();
        services.AddSingleton<PipelineChannel>();
        services.AddSingleton<IPipelineEventIngress, PipelineEventIngress>();
        // IWakeWordSpotter 不在此注册：采集尚未进 DI，且 Native AOT 未验证。加载失败必须降级，不能在启动时拉起本机库。
        // IAsrEngine / IPolishEngine 不在此注册：进程内宿主尚未接入，HTTP 降级不能抢在默认引擎之前启动。
        services.AddSingleton<TextInjectionPipeline>();
        services.AddSingleton<InjectionEventPublisher>();
        services.AddSingleton<AppStateMachine>();
        services.AddSingleton<IPipelineEffectSink, NullPipelineEffectSink>();
        services.AddSingleton<PipelineHostedService>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    private static string ResolveLogDirectory(AppOptions options, string installDirectory, string userDataDirectory)
    {
        var resolver = new PathResolver(installDirectory, userDataDirectory);
        return resolver.ResolveUserData(options.Paths.LogDir);
    }
}
