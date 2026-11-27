using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Platform.Shell;
using Netor.Sayinput.Infrastructure.Platform.Clipboard;
using Netor.Sayinput.Infrastructure.Platform.Injection;

namespace Netor.Sayinput.Infrastructure.Composition;

/// <summary>
/// 基础设施已落地组件的 DI 注册扩展（M13/M14）。组合根调用本扩展，把 Domain 接口绑定到具体实现。
/// 尚未实现的引擎 / 音频 / 回填等组件（M01–M12）不在此注册，留待对应阶段落地后补充。
/// </summary>
public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddSayinputInfrastructure(
        this IServiceCollection services,
        string installDirectory,
        string userDataDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(installDirectory);
        ArgumentNullException.ThrowIfNull(userDataDirectory);

        // 平台路径（M13）：安装目录（只读资源）与用户数据目录（可写数据）。
        services.AddSingleton(_ => new PathResolver(installDirectory, userDataDirectory));

        // 强类型配置（M13）：迁移器按 FromVersion 排序后由 JsonAppSettings 编排。
        services.AddSingleton<IConfigMigrator, V1ToV2ConfigMigrator>();
        services.AddSingleton<IAppSettings>(sp => new JsonAppSettings(
            Path.Combine(userDataDirectory, "config.json"),
            sp.GetServices<IConfigMigrator>().ToList(),
            sp.GetRequiredService<ILogger<JsonAppSettings>>()));

        // 首次运行初始化（M13）。
        services.AddSingleton(sp => new DirectoryInitializer(
            installDirectory,
            userDataDirectory,
            sp.GetRequiredService<ILogger<DirectoryInitializer>>()));

        // 单实例与崩溃处理（M14）。
        services.AddSingleton(sp => new SingleInstanceLock(installDirectory));
        services.AddSingleton(sp => new CrashRecovery(
            Path.Combine(userDataDirectory, "logs")));
        services.AddSingleton<CrashHandler>();

        services.AddSingleton<IClipboardService, WindowsClipboardService>();
        services.AddSingleton<ITextInjector, WindowsTextInjector>();

        return services;
    }
}
