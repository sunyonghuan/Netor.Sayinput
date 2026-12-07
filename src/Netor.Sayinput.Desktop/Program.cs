using System.Diagnostics;
using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Desktop.Composition;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Platform.Update;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop;

public static class Program
{
    private static readonly TimeSpan ParentExitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(45);

    public static IServiceProvider Services { get; private set; } = null!;

    public static DesktopServices Host { get; private set; } = null!;

    public static string UserDataDirectory { get; private set; } = "";

    [STAThread]
    public static void Main(string[] args)
    {
        if (CompositionRoot.TryRunDeviceProbe(args)) return;

        var install = AppContext.BaseDirectory;
        UserDataDirectory = UserDataLocation.Current(install);
        if (IsApplyUpdate(args, out var parentPid))
        {
            ApplyAndRelaunch(install, UserDataDirectory, parentPid);
            return;
        }

        var migrationFailures = CompositionRoot.ImportLegacyData(UserDataDirectory);
        var options = LoadSettings(install, UserDataDirectory);
        Services = CompositionRoot.Build(options, install, UserDataDirectory);
        if (migrationFailures > 0)
        {
            Services.GetRequiredService<ILoggerFactory>().CreateLogger("LegacyDataMigrator")
                .LogWarning("旧用户数据迁移有 {FailureCount} 项失败，源目录已保留", migrationFailures);
        }
        Host = CompositionRoot.CreateHost(Services, UserDataDirectory);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            // 品牌色交给 Arc 的 accent 家族：主按钮底色、描边、悬停与焦点环都由它派生，
            // XAML 里不再手写按钮底色，也就不会出现「品牌色底 + 主题黑边框」这种混搭（05 §9.1）。
            .UseArc(arc => arc
                .UseArcControls()
                .WithTheme(theme => theme
                    .Appearance(ArcAppearance.System)
                    .Accent(BrandAccent.Seed)))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

        if (OperatingSystem.IsLinux())
        {
            builder = ApplyLinuxPlatform(builder);
        }

        return builder;
    }

    /// <summary>
    /// 双层标题栏的修法：ArcWindow 默认把客户区伸进装饰区并自绘 Arc 标题栏，
    /// 而 X11 后端的 <c>X11PlatformOptions.EnableDrawnDecorations</c> 默认是 null，
    /// 即「Avalonia 不接管装饰」，窗口管理器仍会画一层系统标题栏，于是出现两层。
    /// <para>
    /// 默认策略是打开该开关（由 Avalonia 接管装饰），ArcWindow 的空装饰主题生效，
    /// 只留 Arc 自己画的那一条。但各家窗口管理器的 CSD 支持程度不一致，
    /// 所以策略可由 <c>SAYINPUT_X11_CSD</c> 改为交回窗口管理器——真机发现仍然双层时不用重新编译。
    /// </para>
    /// <para>
    /// 单独一个 NoInlining 方法：<c>X11PlatformOptions</c> 在 Avalonia.X11 程序集里，
    /// Windows/macOS 的发布产物可能不带它，不能让 JIT 在非 Linux 平台上解析这个类型。
    /// Avalonia 12.1.6 把这个开关标为实验性（AVALONIA_X11_CSD），仓库把警告当错误，故就地关闭该诊断。
    /// </para>
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static AppBuilder ApplyLinuxPlatform(AppBuilder builder)
    {
#pragma warning disable AVALONIA_X11_CSD
        var mode = X11DecorationPolicy.Current();
        return builder.With(new X11PlatformOptions
        {
            EnableDrawnDecorations = X11DecorationPolicy.UsesDrawnDecorations(mode),
        });
#pragma warning restore AVALONIA_X11_CSD
    }

    private static void ApplyAndRelaunch(string install, string userData, int parentPid)
    {
        var updater = CreateUpdater(install, userData);
        var executable = Environment.ProcessPath;
        var applied = updater.ApplyPending(() => UpdateProcess.WaitForExit(parentPid, ParentExitTimeout));
        if (UpdateHandoff.Decide(applied.Succeeded, healthy: false, exitedEarly: false) == UpdateHandoffAction.RelaunchPrevious)
        {
            UpdateProcess.TryStart(executable, string.Empty, out _);
            return;
        }

        if (!UpdateProcess.TryStart(executable, string.Empty, out var child) || child is null)
        {
            updater.RollbackLast();
            UpdateProcess.TryStart(executable, string.Empty, out _);
            return;
        }

        var deadline = DateTime.UtcNow + HealthTimeout;
        while (true)
        {
            var healthy = File.Exists(updater.HealthPath);
            var timedOut = DateTime.UtcNow >= deadline;
            var action = UpdateHandoff.Decide(true, healthy, child.HasExited || (timedOut && !healthy));
            if (action == UpdateHandoffAction.Done)
            {
                return;
            }

            if (action == UpdateHandoffAction.Wait)
            {
                Thread.Sleep(200);
                continue;
            }

            TryKill(child);
            updater.RollbackLast();
            UpdateProcess.TryStart(executable, string.Empty, out _);
            return;
        }
    }

    private static FileAppUpdater CreateUpdater(string install, string userData)
    {
        var settings = new FrozenSettings(LoadSettings(install, userData));
        return new FileAppUpdater(
            install,
            userData,
            settings,
            NullLogger<FileAppUpdater>.Instance,
            new HttpUpdateTransport(),
            UpdateVersion.FromAssembly(typeof(Program).Assembly));
    }

    private static AppOptions LoadSettings(string install, string userData)
    {
        try
        {
            new DirectoryInitializer(install, userData, NullLogger<DirectoryInitializer>.Instance)
                .EnsureInitialized();
            // 引导预读也必须带首启种子：这次读到的默认值决定了日志目录以外的路径，
            // 若这里用硬编码默认，线上包首启会先按本地引擎建一遍服务，随后被真值推翻。
            var seed = new EditionProfileReader(install).Read().Options;
            return new JsonAppSettings(
                Path.Combine(userData, "config.json"),
                [new V1ToV2ConfigMigrator()],
                NullLogger<JsonAppSettings>.Instance,
                // 引导阶段只为拿日志目录等路径，不需要也不应该改盘：
                // 这里没有文件日志，改了也没人记录。真正的自愈交给 DI 里带真实 logger 的实例。
                repairOnLoad: false,
                firstRunDefaults: seed).Current;
        }
        catch (Exception)
        {
            return new AppOptions();
        }
    }

    private static bool IsApplyUpdate(string[] args, out int parentPid)
    {
        parentPid = 0;
        for (var i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], "--apply-update", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (i + 1 < args.Length)
            {
                int.TryParse(args[i + 1], out parentPid);
            }

            return true;
        }

        return false;
    }

    private static void TryKill(Process child)
    {
        try
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // 进程已经退出，或当前平台拒绝结束进程。回滚仍继续。
        }
    }

    /// <summary>安装进程只读启动时的配置快照，不保存、不重载。</summary>
    private sealed class FrozenSettings(AppOptions current) : IAppSettings
    {
        public AppOptions Current { get; } = current;

        public event EventHandler<AppOptions>? Changed
        {
            add { }
            remove { }
        }

        public AppOptions Reload() => Current;

        public Task SaveAsync(AppOptions options, CancellationToken ct) => Task.CompletedTask;
    }
}
