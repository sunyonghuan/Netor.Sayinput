using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>
/// 直连微软朗读服务的在线合成（策划 01 §远程合成后备）。不需要自建服务端，
/// 也不需 API Key，只要求能访问微软朗读接口（FR-TTS-09）。
/// </summary>
/// <remarks>
/// 输出固定为 MP3，是否可播由播放侧决定：Windows 先转 WAV，
/// macOS/Linux 交给 <c>afplay</c>/<c>ffplay</c> 一类外部播放器。
/// </remarks>
internal sealed class EdgeSpeechSynthesizer : ISpeechSynthesizer
{
    /// <summary>后端名，写日志与设置页显示都用它。</summary>
    public const string BackendName = "Edge";

    /// <summary>默认中文女声「晓晓」。用户可用 speech.voiceName 换成同接口的其他音色。</summary>
    public const string DefaultVoice = "zh-CN-XiaoxiaoNeural";

    /// <summary>正文上限。超过时按 Edge 的句长上限截断，避免整句被服务端拒绝。</summary>
    private const int MaxTextLength = 2_000;

    private readonly Func<SpeechOptions> _options;
    private readonly ILogger? _logger;
    private readonly Func<EdgeTtsClient> _clientFactory;

    public EdgeSpeechSynthesizer(
        Func<SpeechOptions> options,
        ILogger? logger = null,
        Func<EdgeTtsClient>? clientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        _clientFactory = clientFactory ?? (() => new EdgeTtsClient());
    }

    public string ActiveBackend => BackendName;

    public async Task<SynthesizedAudio?> SynthesizeAsync(
        string text,
        SynthesisOptions options,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var speech = _options();
        var trimmed = text.Trim();
        if (trimmed.Length > MaxTextLength)
        {
            trimmed = trimmed[..MaxTextLength];
            _logger?.LogWarning("[TTS] Edge 文本超过 {Limit} 字，已截断。", MaxTextLength);
        }

        var voice = string.IsNullOrWhiteSpace(options.VoiceName) ? speech.VoiceName : options.VoiceName;
        if (string.IsNullOrWhiteSpace(voice))
            voice = DefaultVoice;
        var rate = options.Rate > 0 ? options.Rate : speech.Rate;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Math.Clamp(speech.TimeoutMs, 1_000, 120_000));

        await using var client = _clientFactory();
        EdgeResult result;
        try
        {
            result = await client.SynthesizeAsync(trimmed, voice.Trim(), rate, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning("[TTS] Edge 请求超时 ({Timeout}ms)。", speech.TimeoutMs);
            return null;
        }

        if (!result.Succeeded)
        {
            _logger?.LogWarning("[TTS] Edge 合成失败: {Error}", result.Error ?? "原因未知");
            return null;
        }

        var bytes = result.Audio!;
        if (!LooksLikeMp3(bytes))
        {
            _logger?.LogWarning("[TTS] Edge 返回的不是 MP3，已丢弃: {Head} 字节={Bytes}",
                Convert.ToHexString(bytes.AsSpan(0, Math.Min(8, bytes.Length))), bytes.Length);
            return null;
        }

        _logger?.LogInformation("[TTS] Edge 合成成功: {Bytes} 字节, 音色 {Voice}", bytes.Length, voice);
        return new SynthesizedAudio(bytes, AudioFormat.Mp3);
    }

    /// <summary>MP3 判定：ID3 标签或同步帧头都算。</summary>
    internal static bool LooksLikeMp3(ReadOnlySpan<byte> content)
    {
        if (content.Length < 3)
            return false;
        if (content[0] == (byte)'I' && content[1] == (byte)'D' && content[2] == (byte)'3')
            return true;
        return content[0] == 0xFF && (content[1] & 0xE0) == 0xE0;
    }
}
