using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Injection;
using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.Reminders;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.Providers;
using Netor.Sayinput.Application.Speech;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Composition;
using Netor.Sayinput.Infrastructure.Logging;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Platform.Input;
using Netor.Sayinput.Infrastructure.Platform.Shell;
using Netor.Sayinput.Infrastructure.Platform.Update;
using Netor.Sayinput.Infrastructure.Providers;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Composition;

/// <summary>
/// 唯一的依赖注入组合根。注册本身不打开麦克风、不加载模型。
/// </summary>
public static class CompositionRoot
{
    internal static bool TryRunDeviceProbe(string[] args)
    {
        if (args.Length != 2 || args[0] != Netor.Sayinput.Infrastructure.Inference.ComputeDeviceProbe.ProbeArgument) return false;
        Environment.ExitCode = Netor.Sayinput.Infrastructure.Inference.ComputeDeviceProbe.RunWorker(args[1]);
        return true;
    }

    public static IServiceProvider Build(
        AppOptions options,
        string installDirectory,
        string userDataDirectory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(installDirectory);
        ArgumentNullException.ThrowIfNull(userDataDirectory);

        var services = new ServiceCollection();
        services.AddSingleton(options);
        var logDirectory = ResolveLogDirectory(options, installDirectory, userDataDirectory);
        services.AddLogging(builder => builder.AddSayinputFileLogger(logDirectory));
        services.AddSayinputInfrastructure(installDirectory, userDataDirectory);
        services.AddSingleton<TextInjectionCoordinator>();
        services.AddSingleton<PipelineChannel>();
        services.AddSingleton<IPipelineEventIngress, PipelineEventIngress>();
        services.AddSayinputProviders(
            ProviderPaths.Create(Path.Combine(installDirectory, "speechs"), userDataDirectory));
        services.AddSingleton<IProviderRegistry>(sp => new ProviderRegistry(
            sp.GetRequiredService<IManifestSource>(),
            sp.GetRequiredService<ManifestValidator>(),
            sp.GetRequiredService<ILogger<ProviderRegistry>>(),
            ProviderRuntimeId.Current));
        services.AddSingleton(sp => new ProviderSettingsViewModel(
            sp.GetRequiredService<IProviderRegistry>(),
            sp.GetRequiredService<IProviderConfigStore>(),
            sp.GetRequiredService<IProviderCliRunner>(),
            sp.GetRequiredService<ISpeechStreamClient>(),
            sp.GetRequiredService<IAppSettings>()));
        services.AddSayinputInference(options);
        services.AddSayinputReminders();
        services.AddSayinputAudio(options);
        services.AddSayinputSpeech(userDataDirectory);
        services.AddSingleton<TextInjectionPipeline>();
        services.AddSingleton<InjectionEventPublisher>();
        services.AddSingleton<AppStateMachine>();
        services.AddSingleton<IPipelineEffectSink, NullPipelineEffectSink>();
        services.AddSingleton<ITextBufferService, TextBufferService>();
        services.AddSingleton<TranscriptionPipeline>();
        services.AddSingleton<WarmupCoordinator>();
        services.AddSingleton<DeferredSegmentQueue>();
        services.AddSingleton<IPttSessionOrchestrator, PttSessionOrchestrator>();
        services.AddSingleton<IPipelineEffectExecutor, PipelineEffectExecutor>();
        services.AddSingleton<PipelineHostedService>();
        services.AddSingleton<IGlobalHotkey, GlobalHotkeyPump>();
        services.AddSingleton<ISpeechService>(sp => new SpeechService(
            sp.GetRequiredService<ISpeechSynthesizer>(),
            sp.GetRequiredService<IAudioPlayer>(),
            sp.GetRequiredService<IEchoGuard>(),
            sp.GetRequiredService<IAppSettings>(),
            logger: sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SpeechService>>()));
        services.AddSingleton<INagAnnouncer, SpeechNagAnnouncer>();
        services.AddSingleton<NagCoordinator>();
        services.AddSingleton<ReminderScheduler>();
        services.AddSingleton<SessionRuntime>();
        services.AddSingleton(sp => new SettingsViewModel(
            sp.GetRequiredService<IAppSettings>(),
            sp.GetRequiredService<IAudioSource>(),
            sp.GetRequiredService<IGlobalHotkey>(),
            sp.GetRequiredService<IAutostart>(),
            sp.GetRequiredService<IComputeDeviceProbe>(),
            options.Asr,
            sp.GetService<IInferenceHost>(),
            sp.GetRequiredService<IStaticTermStore>(),
            sp.GetRequiredService<ProviderSettingsViewModel>(),
            sp.GetService<IOnlineModelCatalog>()));
        services.AddSingleton(sp => new ShellViewModel(
            sp.GetRequiredService<AppStateMachine>(),
            sp.GetRequiredService<ITextBufferService>(),
            sp.GetRequiredService<IPipelineEventIngress>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<IAppSettings>(),
            sp.GetRequiredService<SettingsViewModel>(),
            new PathResolver(installDirectory, userDataDirectory).ResolveUserData(options.Paths.HistoryDir)));
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    public static DesktopServices CreateHost(IServiceProvider services, string userDataDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(userDataDirectory);
        return new DesktopServices(
            services.GetRequiredService<ShellViewModel>(),
            services.GetRequiredService<IAppSettings>(),
            services.GetRequiredService<IPipelineEventIngress>(),
            services.GetRequiredService<SingleInstanceLock>(),
            services.GetRequiredService<SessionRuntime>(),
            services.GetRequiredService<DirectoryInitializer>(),
            services.GetRequiredService<ModelIntegrityProbe>(),
            services.GetRequiredService<IAppUpdater>(),
            services.GetRequiredService<IAutostart>(),
            services.GetRequiredService<SettingsViewModel>(),
            userDataDirectory);
    }

    private static string ResolveLogDirectory(AppOptions options, string installDirectory, string userDataDirectory)
    {
        var resolver = new PathResolver(installDirectory, userDataDirectory);
        return resolver.ResolveUserData(options.Paths.LogDir);
    }
}
