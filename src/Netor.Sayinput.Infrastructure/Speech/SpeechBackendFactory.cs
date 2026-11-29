using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
namespace Netor.Sayinput.Infrastructure.Speech;

internal interface ISpeechBackendFactory
{
    ISpeechSynthesizer? CreatePrimary(SpeechBackendKind kind, SpeechOptions speech);

    ISpeechSynthesizer? CreateFallback(SpeechBackendKind kind, SpeechOptions speech);
}

/// <summary>按 speech.backend 选择主合成和后备。调用时不发声。</summary>
internal sealed class SpeechBackendFactory : ISpeechBackendFactory
{
    private readonly IAppSettings _settings;
    private readonly HttpSpeechSynthesizer _http;
    private readonly PlatformSpeechSynthesizer _platform;
    private readonly PlatformSpeechSynthesizer _sapi;
    private readonly PlatformSpeechSynthesizer _local;

    public SpeechBackendFactory(IAppSettings settings, ISpeechCommandRunner? commands = null, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        var runner = commands ?? new ProcessSpeechCommandRunner();
        _http = new HttpSpeechSynthesizer(new SocketsHttpHandler(), () => _settings.Current.Speech, logger);
        _platform = new PlatformSpeechSynthesizer(runner, LocalSpeechKind.PlatformFallback);
        _sapi = new PlatformSpeechSynthesizer(runner, LocalSpeechKind.WindowsSapiOnly);
        _local = new PlatformSpeechSynthesizer(runner, LocalSpeechKind.CrossPlatformLocal);
    }

    public ISpeechSynthesizer? CreatePrimary(SpeechBackendKind kind, SpeechOptions speech)
    {
        if (kind == SpeechBackendKind.WindowsSapi)
            return OperatingSystem.IsWindows() ? _sapi : null;
        return HttpSpeechSynthesizer.ResolveEndpoint(speech.Endpoint) is null ? null : _http;
    }

    public ISpeechSynthesizer? CreateFallback(SpeechBackendKind kind, SpeechOptions speech) => kind switch
    {
        SpeechBackendKind.WindowsSapi => null,
        SpeechBackendKind.CrossPlatform => _local,
        _ => null,
    };
}
