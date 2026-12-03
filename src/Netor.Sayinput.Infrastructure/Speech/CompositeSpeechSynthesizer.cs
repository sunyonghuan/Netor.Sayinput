using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>
/// 按合成链逐个尝试（策划 01 §选择后端、FR-TTS-03、FR-TTS-07、FR-TTS-09）。
/// 主后端按指数退避重试，之后依次交给在线直连与平台本地；全部失败则静默。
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
            options.Rate > 0 ? options.Rate : speech.Rate,
            // 缓存开关必须原样带下去：试听走 Cache=false，中间层丢掉它就会误写提示音缓存。
            options.Cache);
        // 单次覆盖优先：设置页试听要能试不同的合成后端，而不必先保存再试。
        // 空值表示“跟随配置”，此时用已保存的 speech.backend。
        var backend = string.IsNullOrWhiteSpace(options.Backend) ? speech.Backend : options.Backend;
        var kind = SpeechBackend.Parse(backend);
        var chain = _factory.CreateChain(kind, speech);
        var retries = Math.Clamp(speech.RetryCount, 0, 2);

        for (var index = 0; index < chain.Count; index++)
        {
            var synthesizer = chain[index];
            // 只有主后端重试；后备后端失败就换下一个，避免整条链放大延迟。
            var attempts = index == 0 ? retries + 1 : 1;
            for (var attempt = 0; attempt < attempts; attempt++)
            {
                var audio = await InvokeAsync(synthesizer, text, merged, cancellationToken).ConfigureAwait(false);
                if (audio is not null)
                {
                    _active = synthesizer.ActiveBackend;
                    if (index > 0)
                    {
                        _logger?.LogInformation(
                            "[TTS] 已降级到 {Backend}（前序 {Count} 个后端未成功）。",
                            synthesizer.ActiveBackend,
                            index);
                    }

                    return audio;
                }

                if (attempt + 1 >= attempts)
                    break;
                await _delay(TimeSpan.FromMilliseconds(200 * (1 << attempt)), cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        _logger?.LogWarning(
            "[TTS] 语音合成失败，已跳过。后端链 {Chain}。",
            chain.Count == 0 ? "None" : string.Join(" → ", chain.Select(s => s.ActiveBackend)));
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
