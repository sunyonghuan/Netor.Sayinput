using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;
using Netor.Sayinput.Infrastructure.Hotwords;
using Netor.Sayinput.Infrastructure.Inference;
using Netor.Sayinput.Infrastructure.Platform.Automation;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Platform.Injection;
using Netor.Sayinput.Infrastructure.Platform.Shell;
using Netor.Sayinput.Infrastructure.Platform.Update;
using Netor.Sayinput.Infrastructure.Providers;
using Netor.Sayinput.Infrastructure.Reminders;
using Netor.Sayinput.Infrastructure.Speech;
using Netor.Sayinput.Infrastructure.Wake;

namespace Netor.Sayinput.Infrastructure.Composition;

/// <summary>
/// 基础设施已落地组件的 DI 注册。组合根调用本扩展。
/// 推理注册本身不加载模型。唤醒检测器只在采集启动时准备。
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

        services.AddSingleton(_ => new PathResolver(installDirectory, userDataDirectory));
        services.AddSingleton<IComputeDeviceProbe, ComputeDeviceProbe>();
        services.AddSingleton<IConfigMigrator, V1ToV2ConfigMigrator>();
        services.AddSingleton(sp => new EditionProfileReader(
            installDirectory,
            sp.GetRequiredService<ILogger<EditionProfileReader>>()));
        // 读一次就缓存：设置页要显示「当前安装是本地版还是线上版」，
        // 这个值在进程生命周期内不会变（换卷必须重装/重解包）。
        services.AddSingleton(sp => sp.GetRequiredService<EditionProfileReader>().Read());
        services.AddSingleton<IAppSettings>(sp => new JsonAppSettings(
            Path.Combine(userDataDirectory, "config.json"),
            sp.GetServices<IConfigMigrator>().ToList(),
            sp.GetRequiredService<ILogger<JsonAppSettings>>(),
            repairOnLoad: true,
            // 种子只在用户配置不存在或缺键时生效，不覆盖已有 config.json。
            firstRunDefaults: sp.GetRequiredService<EditionProfile>().Options));
        services.AddSingleton(sp => new DirectoryInitializer(
            installDirectory,
            userDataDirectory,
            sp.GetRequiredService<ILogger<DirectoryInitializer>>()));
        services.AddSingleton(sp => new ModelIntegrityProbe(
            installDirectory,
            userDataDirectory,
            sp.GetRequiredService<ILogger<ModelIntegrityProbe>>()));
        services.AddSingleton<IAppUpdater>(sp => new FileAppUpdater(
            installDirectory,
            userDataDirectory,
            sp.GetRequiredService<IAppSettings>(),
            sp.GetRequiredService<ILogger<FileAppUpdater>>(),
            new HttpUpdateTransport(),
            UpdateVersion.FromAssembly(Assembly.GetEntryAssembly() ?? typeof(FileAppUpdater).Assembly)));
        services.AddSingleton(sp => new SingleInstanceLock(installDirectory));
        services.AddSingleton<IAutostart>(_ => PlatformAutostart.Create());
        services.AddSingleton(sp => new CrashRecovery(Path.Combine(userDataDirectory, "logs")));
        services.AddSingleton<CrashHandler>();
        services.AddSingleton<ICrashDumpSink>(_ => new CrashDumpSink(Path.Combine(userDataDirectory, "logs")));
        services.AddSingleton<IClipboardService>(_ => PlatformInjection.CreateClipboard());
        services.AddSingleton<ITextInjector>(_ => PlatformInjection.CreateInjector());
        services.AddSingleton<IWakeKeywordFileProvider, WakeKeywordFileProvider>();
        return services;
    }

    /// <summary>
    /// 按 asr.engine × polish.engine 注册转写与整理。不在这里加载模型。
    /// 两个引擎分开注册：asr.engine 只管转写，polish.engine 只管整理、提词与提醒解析。
    /// 进程内推理对与 <see cref="IInferenceHost"/> 只在
    /// <see cref="InferenceTopology.NeedsInProcessHost"/> 为 true 时注册；
    /// 纯线上配置下容器里既没有 pair 也没有宿主，用户不会为用不到的本地推理付显存。
    /// 注册本身不加载模型：宿主要到 <c>LoadAsync</c> 才读权重。
    /// </summary>
    public static IServiceCollection AddSayinputInference(this IServiceCollection services, AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        var polishOnline = options.Polish.Engine == PolishEngineKind.Online;
        // 是否需要进程内推理宿主：判据在 Domain，这里只消费，不重复推导。
        var needsHost = InferenceTopology.NeedsInProcessHost(options.Asr, options.Polish);

        // 线上接口的传输层与模型目录不分引擎注册：设置页切到线上后要立刻能拉模型列表，
        // 而拉列表不联网、不加载模型，不会给本地推理添麻烦。
        services.AddOnlineSettings();
        // Http 分支自带整理实现，早返回：即使判据对 Http + Local 返回 true，
        // 也不得据此给 Http 注册进程内推理对。
        if (options.Asr.Engine == AsrEngineKind.Http)
        {
            services.AddSingleton(sp => HttpInferenceFactory.Create(
                options.Asr,
                options.Polish,
                sp.GetRequiredService<PathResolver>(),
                sp.GetRequiredService<ILoggerFactory>()));
            services.AddSingleton<IAsrEngine>(sp => sp.GetRequiredService<HttpInferencePair>().Asr);
            if (!polishOnline)
            {
                services.AddSingleton<IPolishEngine>(sp => sp.GetRequiredService<HttpInferencePair>().Polish);
                return services;
            }

            return services.AddOnlinePolish();
        }

        if (needsHost)
        {
            services.AddSingleton(sp => InProcessInferenceFactory.Create(
                options.Asr,
                options.Polish,
                sp.GetRequiredService<PathResolver>(),
                sp.GetRequiredService<ILoggerFactory>()));
            services.AddSingleton<IInferenceHost>(sp => sp.GetRequiredService<InProcessInferencePair>().Host);
        }

        if (options.Asr.Engine == AsrEngineKind.Provider)
        {
            // 供应商子进程为主，进程内宿主作为回落（05 §7.3）：两者共用同一份进程内实现。
            // AllowLocalFallback 关掉时不传回落：供应商不可用就该直接报错，
            // 而不是把本地大模型悄悄加载进显存——只想用线上的用户不该为兜底付显存。
            //
            // 预览 Sink 按 asr.streamingPreview 显式注入：关掉后这里就是 null，
            // 引擎不会产生任何 Publish 调用，回到整句出字（语音识别/策划/01 §6.1）。
            services.AddSingleton<IAsrEngine>(sp => new ProviderAsrEngine(
                sp.GetRequiredService<IProviderRegistry>(),
                sp.GetRequiredService<ISpeechStreamClient>(),
                sp.GetRequiredService<ILogger<ProviderAsrEngine>>(),
                options.Asr.AllowLocalFallback && needsHost
                    ? sp.GetRequiredService<InProcessInferencePair>().Asr
                    : null,
                time: null,
                preview: options.Asr.StreamingPreview ? sp.GetService<ITranscriptionPreviewSink>() : null,
                asr: options.Asr));
        }
        else
        {
            services.AddSingleton<IAsrEngine>(sp => sp.GetRequiredService<InProcessInferencePair>().Asr);
        }

        if (!polishOnline)
        {
            // polish.engine=Local 时 needsHost 必为 true（判据第三个条件），所以这里
            // GetRequiredService 安全；改判据时不得让本分支失去 pair。
            services.AddSingleton<IPolishEngine>(sp => sp.GetRequiredService<InProcessInferencePair>().Polish);
            return services;
        }

        return services.AddOnlinePolish();
    }

    /// <summary>
    /// 采集旁路的惰性转发器。流式能力由上层引擎决定，这里不做判断：
    /// 解析到就转发，解析不到就当没有（进程内推理）。
    /// </summary>
    private static IStreamingAudioTap StreamingTap(IServiceProvider sp) =>
        new StreamingAudioTapRelay(() => sp.GetService<IStreamingAudioTap>());

    /// <summary>
    /// 线上接口的公共部分：一次 HTTP 传输层 + 模型目录。不联网、不加载模型。
    /// 工具层与目录都是单例，释放交给容器；HttpChatTransport 不释放外部传入的 handler。
    /// </summary>
    private static IServiceCollection AddOnlineSettings(this IServiceCollection services)
    {
        services.AddSingleton<HttpMessageHandler>(_ => new SocketsHttpHandler());
        services.AddSingleton(sp => new HttpChatTransport(
            sp.GetRequiredService<HttpMessageHandler>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger<HttpChatTransport>()));
        services.AddSingleton<IOnlineModelCatalog>(sp => new OnlineModelCatalog(
            sp.GetRequiredService<HttpChatTransport>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger<OnlineModelCatalog>()));
        return services;
    }

    /// <summary>
    /// 线上整理引擎。调用前 <see cref="AddOnlineSettings"/> 必须已执行。
    /// 不在线上路径上做单飞（共享信号量），否则读屏提词会阻塞手动整理。
    /// </summary>
    private static IServiceCollection AddOnlinePolish(this IServiceCollection services)
    {
        services.AddSingleton<IPolishEngine>(sp => new OnlinePolishEngine(
            sp.GetRequiredService<IAppSettings>(),
            sp.GetRequiredService<HttpChatTransport>(),
            sp.GetRequiredService<PathResolver>(),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger<OnlinePolishEngine>()));
        return services;
    }

    /// <summary>注册提醒存储。调用时不加载模型，也不启动到点检查。</summary>
    public static IServiceCollection AddSayinputReminders(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IReminderService, ReminderService>();
        return services;
    }

    /// <summary>注册合成与播放。调用时不发声，也不打开输出设备。</summary>
    public static IServiceCollection AddSayinputSpeech(this IServiceCollection services, string userDataDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(userDataDirectory);
        services.AddSingleton<ISpeechBackendFactory>(sp => new SpeechBackendFactory(
            sp.GetRequiredService<IAppSettings>(),
            logger: sp.GetRequiredService<ILogger<SpeechBackendFactory>>()));
        services.AddSingleton<IMp3ToWavTranscoder>(sp => new Mp3ToWavTranscoder(
            sp.GetRequiredService<ILogger<Mp3ToWavTranscoder>>()));
        services.AddSingleton<ISpeechSynthesizer>(sp =>
        {
            var settings = sp.GetRequiredService<IAppSettings>();
            var composite = new CompositeSpeechSynthesizer(
                settings,
                sp.GetRequiredService<ISpeechBackendFactory>(),
                sp.GetRequiredService<ILogger<CompositeSpeechSynthesizer>>());
            return new CachingSpeechSynthesizer(
                composite,
                sp.GetRequiredService<IMp3ToWavTranscoder>(),
                () => settings.Current.Speech,
                Path.Combine(userDataDirectory, "tts-cache"),
                () => SpeechBackend.Parse(settings.Current.Speech.Backend),
                sp.GetRequiredService<ILogger<CachingSpeechSynthesizer>>());
        });
        services.AddSingleton<IAudioPlayer>(sp => new PlatformAudioPlayer(
            sp.GetRequiredService<IMp3ToWavTranscoder>(),
            logger: sp.GetRequiredService<ILogger<PlatformAudioPlayer>>()));
        return services;
    }

    /// <summary>注册采集、切句和唤醒。调用时不打开麦克风，也不加载 KWS。</summary>
    public static IServiceCollection AddSayinputAudio(this IServiceCollection services, AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.AddSingleton<IAudioSource>(sp => PlatformAudioSource.Create(sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton(_ => new EchoGuard(options.Audio.EchoTailSeconds));
        services.AddSingleton<IEchoGuard>(sp => sp.GetRequiredService<EchoGuard>());
        services.AddSingleton(_ => new PrerollRingBuffer(
            PrerollRingBuffer.SampleCapacity(options.Audio.SampleRate, options.Ptt.PrerollMs)));
        services.AddSingleton<LazyWakeWordSpotter>();
        services.AddSingleton<IWakeWordSpotter>(sp => sp.GetRequiredService<LazyWakeWordSpotter>());
        services.AddSingleton<IWakeActivator>(sp => sp.GetRequiredService<LazyWakeWordSpotter>());
        services.AddSingleton(sp => new AudioCapture(
            sp.GetRequiredService<IAudioSource>(),
            new AudioBlockQueue(options.Audio.QueueCapacity < 1 ? 256 : options.Audio.QueueCapacity),
            string.IsNullOrWhiteSpace(options.Audio.InputDevice) ? null : options.Audio.InputDevice,
            sp.GetRequiredService<PrerollRingBuffer>(),
            sp.GetRequiredService<EchoGuard>(),
            sp.GetRequiredService<IWakeWordSpotter>(),
            sp.GetRequiredService<IPipelineEventIngress>(),
            () => sp.GetRequiredService<IAsrEngine>().State == EngineState.Ready,
            // 惰性取：流式旁路由上层（Desktop）注册，注册顺序不确定；
            // 而且不能强依赖——没有流式能力时它就是 null，采集照旧。
            StreamingTap(sp)));
        services.AddSingleton<IAudioCapture>(sp => sp.GetRequiredService<AudioCapture>());
        services.AddSingleton<ISpeechSegmenter>(sp => SpeechSegmenterFactory.Create(
            options.Audio,
            options.Ptt,
            sp.GetRequiredService<PathResolver>().ResolveInstall(Path.Combine("models", "silero_vad.onnx")),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("Silero")));
        services.AddSingleton(sp => new AudioPump(
            sp.GetRequiredService<AudioCapture>(),
            sp.GetRequiredService<ISpeechSegmenter>(),
            sp.GetRequiredService<IPipelineEventIngress>(),
            sp.GetRequiredService<ILogger<AudioPump>>()));
        services.AddSingleton<IScreenTextSource>(_ => PlatformScreenTextSource.Create());
        services.AddSingleton<IHotwordProvider>(sp => new FileHotwordProvider(
            sp.GetRequiredService<IAppSettings>(),
            sp.GetRequiredService<PathResolver>(),
            sp.GetRequiredService<IBiasComposer>(),
            sp.GetRequiredService<IScreenTextSource>(),
            sp.GetService<IPolishEngine>(),
            logger: sp.GetService<ILogger<FileHotwordProvider>>()));
        services.AddSingleton<IStaticTermStore>(sp => new StaticTermStore(
            sp.GetRequiredService<IAppSettings>(),
            sp.GetRequiredService<PathResolver>(),
            logger: sp.GetService<ILogger<StaticTermStore>>()));
        services.AddSingleton<IBiasComposer, BiasComposer>();
        return services;
    }
}
