using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>
/// 主合成失败后按指数退避重试，再交给当前平台的后备。两边都失败则静默（FR-TTS-03、FR-TTS-07、TTS-C4）。
/// 不播放，也不写提示音缓存。
/// </summary>
internal sealed class CompositeSpeechSynthesizer : ISpeechSynthesizer
{
    private readonly IAppSettings _settings;
    private readonly ISpeechBackendFactory _factory;
    private readonly ILogger? _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private string _active = "None";

    public CompositeSpeechSynthesizer(
        IAppSettings settings,
        ISpeechBackendFactory factory,
        ILogger? logger = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(factory);
        _settings = settings;
        _factory = factory;
        _logger = logger;
        _delay = delay ?? ((span, token) => Task.Delay(span, token));
    }

    public string ActiveBackend => _active;

    public async Task<SynthesizedAudio?> SynthesizeAsync(
        string text,
        SynthesisOptions options,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var speech = _settings.Current.Speech;
        if (!speech.Enabled)
            return null;

        var merged = new SynthesisOptions(
            options.PreferOnline || speech.PreferOnline,
            string.IsNullOrWhiteSpace(options.VoiceName) ? speech.VoiceName : options.VoiceName,
            options.Rate > 0 ? options.Rate : speech.Rate);
        var kind = SpeechBackend.Parse(speech.Backend);
        var primary = _factory.CreatePrimary(kind, speech);
        var fallback = _factory.CreateFallback(kind, speech);
        var retries = Math.Clamp(speech.RetryCount, 0, 2);

        if (primary is not null)
        {
            for (var attempt = 0; ; attempt++)
            {
                var audio = await InvokeAsync(primary, text, merged, cancellationToken).ConfigureAwait(false);
                if (audio is not null)
                {
                    _active = primary.ActiveBackend;
                    return audio;
                }

                if (attempt >= retries)
                    break;
                await _delay(TimeSpan.FromMilliseconds(200 * (1 << attempt)), cancellationToken).ConfigureAwait(false);
            }
        }

        if (fallback is not null)
        {
            var audio = await InvokeAsync(fallback, text, merged, cancellationToken).ConfigureAwait(false);
            if (audio is not null)
            {
                _active = fallback.ActiveBackend;
                return audio;
            }
        }

        _logger?.LogWarning(
            "语音合成失败，已跳过。主后端 {Primary}，后备 {Fallback}。",
            primary?.ActiveBackend ?? "None",
            fallback?.ActiveBackend ?? "None");
        return null;
    }

    private async Task<SynthesizedAudio?> InvokeAsync(
        ISpeechSynthesizer synthesizer,
        string text,
        SynthesisOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            return await synthesizer.SynthesizeAsync(text, options, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[TTS] 后端 {Backend} 合成异常: '{Text}'", synthesizer.ActiveBackend, text);
            return null;
        }
    }
}
