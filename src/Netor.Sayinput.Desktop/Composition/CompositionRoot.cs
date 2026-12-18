using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Audio;
using Netor.Sayinput.Application.Injection;
using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.Reminders;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.Providers;
using Netor.Sayinput.Application.Realtime;
using Netor.Sayinput.Application.Speech;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Audio;
using Netor.Sayinput.Infrastructure.Composition;
using Netor.Sayinput.Infrastructure.Logging;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Realtime;
using Netor.Sayinput.Infrastructure.Platform.Input;
using Netor.Sayinput.Infrastructure.Platform.Shell;
using Netor.Sayinput.Infrastructure.Platform.Update;
using Netor.Sayinput.Infrastructure.Providers;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Composition;

/// <summary>
/// 唯一的依赖注入组合根。注册本身不打开麦克风、不加载模型。
/// </summary>
public static class CompositionRoot
{
    internal static int ImportLegacyData(string dataDirectory)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(UserDataLocation.EnvironmentVariable)))
            return 0;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(local) ? 0 : LegacyDataMigrator.CopyIfNeeded(Path.Combine(local, "Sayinput"), dataDirectory);
    }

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
        // 同一实例既是三段缓冲也是预览出口：草稿与终稿共用一把锁，落缓冲与清草稿原子完成。
        services.AddSingleton<ITranscriptionPreviewSink>(sp =>
            (ITranscriptionPreviewSink)sp.GetRequiredService<ITextBufferService>());
        services.AddSingleton<TranscriptionPipeline>();
        // 流式会话协调器：采集旁路与执行器共用同一实例。
        // IStreamingAsrSource 由引擎实现；进程内引擎不支持流式，容器里拿不到就是 null，协调器自动退化。
        services.AddSingleton<IStreamingTranscriptionCoordinator>(sp => new StreamingTranscriptionCoordinator(
            sp.GetService<IAsrEngine>() as IStreamingAsrSource,
            sp.GetService<ITranscriptionPreviewSink>(),
            options,
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<StreamingTranscriptionCoordinator>>()));
        // 复合旁路：听写流式协调器与助理上行泵同时收音频；各 tap 内部自行判断是否活跃，未绑定时直接丢弃。
        services.AddSingleton<IStreamingAudioTap>(sp => new CompositeStreamingTap(
        [
            (IStreamingAudioTap)sp.GetRequiredService<IStreamingTranscriptionCoordinator>(),
            sp.GetRequiredService<AssistantUplinkPump>(),
            // 空闲自动挂断（闭环修正 B）：同一份上行音频顺带做本地 Silero VAD，判定用户是否在说话。
            sp.GetRequiredService<VadSpeechActivity>(),
        ]));
        // 助理空闲计时用的用户语音活动源：只在助理会话期间有样本流经旁路，平时不耗算力。
        services.AddSingleton<VadSpeechActivity>(sp => new VadSpeechActivity(
            new PathResolver(installDirectory, userDataDirectory).ResolveInstall(Path.Combine("models", "silero_vad.onnx")),
            options.Audio,
            sp.GetRequiredService<ILogger<VadSpeechActivity>>()));
        // 同一实例以接口暴露：编排器与唤醒入口按 IUserSpeechActivity 解析，不能只注册具体类型。
        services.AddSingleton<IUserSpeechActivity>(sp => sp.GetRequiredService<VadSpeechActivity>());
        services.AddSingleton<WarmupCoordinator>();
        services.AddSingleton<DeferredSegmentQueue>();
        services.AddSingleton<IPttSessionOrchestrator, PttSessionOrchestrator>();
        // 显式工厂：可选参数不会被反射构造填充，助理入口必须显式传入，
        // 否则运行时「说助手模式」永远拿不到 IsEnabled，只能播报不可用。
        // 工厂内延迟解析，故此处可先于 IAssistantWakeHandler 的注册。
        services.AddSingleton<IPipelineEffectExecutor>(sp => new PipelineEffectExecutor(
            sp.GetRequiredService<AppOptions>(),
            sp.GetRequiredService<AppStateMachine>(),
            sp.GetRequiredService<PipelineChannel>(),
            sp.GetRequiredService<IAudioCapture>(),
            sp.GetRequiredService<IAsrEngine>(),
            sp.GetRequiredService<ITextBufferService>(),
            sp.GetRequiredService<TranscriptionPipeline>(),
            sp.GetRequiredService<WarmupCoordinator>(),
            sp.GetRequiredService<TextInjectionCoordinator>(),
            sp.GetRequiredService<ITextInjector>(),
            sp.GetRequiredService<IHotwordProvider>(),
            sp.GetRequiredService<DeferredSegmentQueue>(),
            sp.GetRequiredService<IPttSessionOrchestrator>(),
            sp.GetRequiredService<IWakeActivator>(),
            sp.GetRequiredService<ICrashDumpSink>(),
            sp.GetRequiredService<NagCoordinator>(),
            sp.GetRequiredService<ISpeechService>(),
            logger: sp.GetRequiredService<ILogger<PipelineEffectExecutor>>(),
            preview: sp.GetRequiredService<ITranscriptionPreviewSink>(),
            streaming: sp.GetRequiredService<IStreamingTranscriptionCoordinator>(),
            assistant: sp.GetRequiredService<IAssistantWakeHandler>()));
        // 助理模式（9c 主程序接线）：上行泵、编排器、工具与唤醒入口。
        // 音频旁路：听写流式协调器与助理上行泵经 CompositeStreamingTap 同时收音频（见上方注册）。
        services.AddSingleton<AssistantUplinkPump>();
        // 工具按来源汇总（IAiToolProvider）：注册表从全部来源取工具，当前只有内置来源 BuiltinToolProvider（仅 hang_up）。
        // HangUpTool 的回调需要编排器，编排器又依赖注册表 → 来源 → HangUpTool：回调内延迟解析打破循环，不走 AddHangUpAiTool。
        services.AddSingleton<HangUpTool>(sp => new HangUpTool(
            signal => sp.GetRequiredService<AssistantSessionOrchestrator>().HandleHangUpRequested(signal)));
        services.AddSingleton<IAiToolProvider, BuiltinToolProvider>();
        services.AddSingleton<AiToolRegistry>(sp => new AiToolRegistry(sp.GetServices<IAiToolProvider>()));
        services.AddSingleton<AiToolDispatcher>();
        services.AddSingleton<AssistantSessionOrchestrator>(sp => new AssistantSessionOrchestrator(
            sp.GetRequiredService<AssistantCallStateMachine>(),
            sp.GetRequiredService<AiToolDispatcher>(),
            sp.GetRequiredService<HangUpTool>(),
            onToolResult: null,
            hangUpTimeout: TimeSpan.FromMilliseconds(options.Assistant.HangUpTimeoutMs),
            logger: sp.GetRequiredService<ILogger<AssistantSessionOrchestrator>>(),
            getBusinessRevoked: static session => session is RealtimeProviderProcessHost host
                ? host.BusinessRevoked
                : CancellationToken.None,
            stopInput: static session =>
            {
                if (session is RealtimeProviderProcessHost host)
                {
                    host.StopInput();
                }
            }));
        services.AddSingleton<AssistantCallStateMachine>();
        services.AddSingleton<IRealtimeConversationSessionFactory, RealtimeProviderProcessHost.Factory>();
        services.AddSingleton<IAssistantWakeHandler>(sp => new AssistantWakeHandler(
            sp.GetRequiredService<AssistantSessionOrchestrator>(),
            sp.GetRequiredService<AssistantUplinkPump>(),
            sp.GetRequiredService<IRealtimeConversationSessionFactory>(),
            sp.GetRequiredService<IProviderRegistry>(),
            options,
            sp.GetRequiredService<IAudioCapture>(),
            sp.GetRequiredService<AiToolRegistry>(),
            sp.GetRequiredService<IUserSpeechActivity>(),
            sp.GetRequiredService<ILogger<AssistantWakeHandler>>()));
        services.AddSingleton<PipelineHostedService>(sp => new PipelineHostedService(
            sp.GetRequiredService<PipelineChannel>(),
            sp.GetRequiredService<AppStateMachine>(),
            sp.GetRequiredService<IPipelineEffectSink>(),
            sp.GetRequiredService<IPipelineEffectExecutor>(),
            sp.GetRequiredService<DeferredSegmentQueue>(),
            options,
            sp.GetRequiredService<IPttSessionOrchestrator>(),
            sp.GetRequiredService<ILogger<PipelineHostedService>>(),
            sp.GetRequiredService<IStreamingTranscriptionCoordinator>(),
            sp.GetRequiredService<IAssistantWakeHandler>(),
            sp.GetRequiredService<ISpeechService>()));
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
            sp.GetService<IOnlineModelCatalog>(),
            // 输入设备即存即生效：没注入采集器就只能等重启，用户会以为选了没用。
            sp.GetRequiredService<IAudioCapture>(),
            // 播报试听：注入后才能用未保存的语速试听，否则用户只能“保存-去听-再改”。
            sp.GetRequiredService<ISpeechService>(),
            // 发行版标识：设置页顶部要写明「本次安装：本地版 / 线上版」。
            sp.GetRequiredService<EditionProfile>(),
            // 本地推理运行时是启动时就定下的事实：线上卷没有 runtimes/，
            // 设置页要提前提醒用户别选「进程内」。
            LocalRuntimeCatalog.HasLocalInference(installDirectory)));
        // 字幕出口：编排器的 OnCaption 接到面板 ViewModel（「助手对话时玻璃面板不显示 AI 回复文字」缺陷）。
        // 编排器是单例且先于本工厂注册，这里直接解析并挂回调；回调只写快照，通知由 Tick 按帧同步。
        services.AddSingleton(sp =>
        {
            var orchestrator = sp.GetRequiredService<AssistantSessionOrchestrator>();
            var shell = new ShellViewModel(
                sp.GetRequiredService<AppStateMachine>(),
                sp.GetRequiredService<ITextBufferService>(),
                sp.GetRequiredService<IPipelineEventIngress>(),
                sp.GetRequiredService<IClipboardService>(),
                sp.GetRequiredService<IAppSettings>(),
                sp.GetRequiredService<SettingsViewModel>(),
                new PathResolver(installDirectory, userDataDirectory).ResolveUserData(options.Paths.HistoryDir),
                assistant: sp.GetRequiredService<IAssistantWakeHandler>(),
                logger: sp.GetRequiredService<ILogger<ShellViewModel>>());
            orchestrator.OnCaption = shell.OnAssistantCaption;
            return shell;
        });
        return BuildAndSyncProviders(services, options);
    }

    /// <summary>
    /// 构建容器后立刻把 <c>provider.active.asr</c> 写进注册表，并订阅后续配置变更（05 §7.3）。
    /// 注册表只持有内存字典，不订阅配置就永远不会知道用户选过供应商。
    /// </summary>
    private static IServiceProvider BuildAndSyncProviders(IServiceCollection services, AppOptions options)
    {
        var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });

        SyncProviderSelection(provider);

        var settings = provider.GetRequiredService<IAppSettings>();
        settings.Changed += (_, next) => SyncProviderSelection(provider, next);

        // 启动时需要一次扫描才能报出可用/不可用项；失败不影响启动，注册表会按空选择回落。
        try
        {
            _ = provider.GetRequiredService<IProviderRegistry>().Providers;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            provider.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(CompositionRoot))
                .LogWarning(ex, "供应商目录扫描失败，语音供应商不可用");
        }

        return provider;
    }

    /// <summary>把配置里的供应商选择写入注册表；供启动与配置变更复用。</summary>
    private static void SyncProviderSelection(IServiceProvider provider, AppOptions? options = null)
    {
        var registry = provider.GetRequiredService<IProviderRegistry>();
        var current = options ?? provider.GetRequiredService<IAppSettings>().Current;
        var logger = provider.GetRequiredService<ILogger<ProviderRegistry>>();
        ProviderSelectionSync.ApplyAll(registry, current, logger);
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
