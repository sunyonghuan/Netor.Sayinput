using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Speech;

internal interface ISpeechBackendFactory
{
    /// <summary>主后端。无法使用时返回 null，链里就不含这一级。</summary>
    ISpeechSynthesizer? CreatePrimary(SpeechBackendKind kind, SpeechOptions speech);

    /// <summary>后备后端。没有后备时返回 null。</summary>
    ISpeechSynthesizer? CreateFallback(SpeechBackendKind kind, SpeechOptions speech);

    /// <summary>
    /// 按顺序尝试的完整合成链。第一个是主后端，其余是后备。
    /// 默认实现只有主与后备两级，真实工厂会插入在线直连这一级。
    /// </summary>
    IReadOnlyList<ISpeechSynthesizer> CreateChain(SpeechBackendKind kind, SpeechOptions speech)
    {
        var primary = CreatePrimary(kind, speech);
        var fallback = CreateFallback(kind, speech);
        if (primary is null)
            return fallback is null ? [] : [fallback];
        return fallback is null ? [primary] : [primary, fallback];
    }
}

/// <summary>
/// 按 speech.backend 组装合成链（策划 01 §选择后端）。
/// 顺序固定为：自建服务端 → 微软朗读直连 → 平台本地语音。
/// </summary>
internal sealed class SpeechBackendFactory : ISpeechBackendFactory
{
    private readonly IAppSettings _settings;
    private readonly HttpSpeechSynthesizer _http;
    private readonly EdgeSpeechSynthesizer _edge;
    private readonly PlatformSpeechSynthesizer _platform;
    private readonly PlatformSpeechSynthesizer _sapi;
    private readonly PlatformSpeechSynthesizer _local;

    public SpeechBackendFactory(IAppSettings settings, ISpeechCommandRunner? commands = null, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        var runner = commands ?? new ProcessSpeechCommandRunner();
        _http = new HttpSpeechSynthesizer(new SocketsHttpHandler(), () => _settings.Current.Speech, logger);
        _edge = new EdgeSpeechSynthesizer(() => _settings.Current.Speech, logger);
        _platform = new PlatformSpeechSynthesizer(runner, LocalSpeechKind.PlatformFallback);
        _sapi = new PlatformSpeechSynthesizer(runner, LocalSpeechKind.WindowsSapiOnly);
        _local = new PlatformSpeechSynthesizer(runner, LocalSpeechKind.CrossPlatformLocal);
    }

    public ISpeechSynthesizer? CreatePrimary(SpeechBackendKind kind, SpeechOptions speech) => kind switch
    {
        SpeechBackendKind.WindowsSapi => OperatingSystem.IsWindows() ? _sapi : null,
        SpeechBackendKind.Edge => _edge,
        _ => HttpSpeechSynthesizer.ResolveEndpoint(speech.Endpoint) is null ? null : _http,
    };

    public ISpeechSynthesizer? CreateFallback(SpeechBackendKind kind, SpeechOptions speech) => kind switch
    {
        SpeechBackendKind.WindowsSapi => null,
        SpeechBackendKind.Edge => _platform,
        SpeechBackendKind.CrossPlatform => _local,
        _ => null,
    };

    /// <summary>
    /// 组装完整链。Auto 与 CrossPlatform 在自建服务端之后插入在线直连：
    /// 换机器或交付给没有局域网地址的用户时，这条通道仍可用。
    /// </summary>
    public IReadOnlyList<ISpeechSynthesizer> CreateChain(SpeechBackendKind kind, SpeechOptions speech)
    {
        var chain = new List<ISpeechSynthesizer>(3);

        if (kind == SpeechBackendKind.WindowsSapi)
        {
            if (OperatingSystem.IsWindows())
                chain.Add(_sapi);
            return chain;
        }

        if (kind != SpeechBackendKind.Edge
            && HttpSpeechSynthesizer.ResolveEndpoint(speech.Endpoint) is not null)
        {
            chain.Add(_http);
        }

        chain.Add(_edge);

        if (kind == SpeechBackendKind.CrossPlatform)
            chain.Add(_local);
        else
            chain.Add(_platform);

        return chain;
    }
}
