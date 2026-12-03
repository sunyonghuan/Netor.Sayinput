using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>
/// 提示音磁盘缓存装饰器（策划 03 §FR-VOICECACHE-01）。固定文案首次合成成功后按
/// 「文本+语速+音色+后端」的 SHA-256 落盘；之后命中直接返回，不再调合成接口。
/// MP3 结果先转 WAV 再缓存与播放；磁盘失败仅记日志，不阻断合成。
/// </summary>
internal sealed class CachingSpeechSynthesizer : ISpeechSynthesizer
{
    private const string MetaSuffix = ".meta";
    private const string AudioSuffix = ".wav";

    private readonly ISpeechSynthesizer _inner;
    private readonly IMp3ToWavTranscoder _transcoder;
    private readonly Func<SpeechOptions> _options;
    private readonly string _directory;
    private readonly ILogger? _logger;
    private readonly Func<SpeechBackendKind> _backend;

    public CachingSpeechSynthesizer(
        ISpeechSynthesizer inner,
        IMp3ToWavTranscoder transcoder,
        Func<SpeechOptions> options,
        string cacheDirectory,
        Func<SpeechBackendKind> backend,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(transcoder);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(cacheDirectory);
        ArgumentNullException.ThrowIfNull(backend);
        _inner = inner;
        _transcoder = transcoder;
        _options = options;
        _directory = cacheDirectory;
        _backend = backend;
        _logger = logger;
    }

    public string ActiveBackend => _inner.ActiveBackend;

    public async Task<SynthesizedAudio?> SynthesizeAsync(
        string text,
        SynthesisOptions options,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var speech = _options();
        // 设置页试听用未保存草稿，命中或写入缓存都会串味：要么听到旧语速，要么把草稿音色挤进预加载提示音。
        var cacheable = options.Cache;
        var key = ComputeKey(text, options, speech);
        if (cacheable)
        {
            var cached = await TryLoadAsync(key, cancellationToken).ConfigureAwait(false);
            if (cached is not null)
            {
                _logger?.LogInformation("[TTS] 命中磁盘缓存: '{Text}'", text);
                return cached;
            }
        }

        var audio = await _inner.SynthesizeAsync(text, options, cancellationToken).ConfigureAwait(false);
        if (audio is null)
            return null;

        if (audio.Format == AudioFormat.Mp3)
        {
            var wav = await _transcoder.TranscodeAsync(audio.Data, cancellationToken).ConfigureAwait(false);
            if (wav is null)
            {
                _logger?.LogWarning("[TTS] MP3 转码失败，本次播报跳过: '{Text}'", text);
                return null;
            }

            audio = new SynthesizedAudio(wav, AudioFormat.WavPcm16);
        }

        if (cacheable && audio.Format == AudioFormat.WavPcm16)
            await TryStoreAsync(key, text, options, audio, cancellationToken).ConfigureAwait(false);

        return audio;
    }

    private async Task<SynthesizedAudio?> TryLoadAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var path = AudioPath(key);
            if (!File.Exists(path))
                return null;

            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            if (bytes.Length == 0 || bytes.Length > HttpSpeechSynthesizer.MaxBytes)
                return null;

            Touch(key);
            return new SynthesizedAudio(bytes, AudioFormat.WavPcm16);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[TTS] 读取磁盘缓存失败，按未命中处理。");
            return null;
        }
    }

    /// <summary>
    /// 写入缓存。meta 里的 backend 要记“本次实际生效的后端”，
    /// 而不是配置里那个，否则排查时看到的与实际出声的不一致。
    /// </summary>
    private async Task TryStoreAsync(
        string key,
        string text,
        SynthesisOptions options,
        SynthesizedAudio audio,
        CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var audioPath = AudioPath(key);
            var tempPath = audioPath + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(tempPath, audio.Data.ToArray(), cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, audioPath, overwrite: true);

            var meta = string.Join('\n',
                "format=WavPcm16",
                "backend=" + EffectiveBackend(options).ToString(),
                "created=" + DateTimeOffset.UtcNow.ToString("O"),
                "text=" + text.Replace("\r", " ").Replace("\n", " "));
            await File.WriteAllTextAsync(MetaPath(key), meta, cancellationToken).ConfigureAwait(false);
            _logger?.LogInformation("[TTS] 磁盘缓存已写入: '{Text}'", text);

            Trim();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[TTS] 写入磁盘缓存失败，不影响本次播报。");
        }
    }

    /// <summary>按最后访问时间淘汰最旧条目，容量沿用 speech.cacheSize。</summary>
    private void Trim()
    {
        try
        {
            var capacity = Math.Clamp(_options().CacheSize, 0, 256);
            var files = new DirectoryInfo(_directory)
                .EnumerateFiles("*" + AudioSuffix)
                .OrderBy(f => f.LastAccessTimeUtc)
                .ToList();
            while (files.Count > capacity)
            {
                var oldest = files[0];
                files.RemoveAt(0);
                TryDelete(oldest.FullName);
                TryDelete(MetaPath(Path.GetFileNameWithoutExtension(oldest.Name)));
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[TTS] 缓存淘汰失败。");
        }
    }

    private void Touch(string key)
    {
        try
        {
            File.SetLastAccessTimeUtc(AudioPath(key), DateTime.UtcNow);
        }
        catch (Exception)
        {
            // 触摸失败只影响淘汰顺序，不影响功能。
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string AudioPath(string key) => Path.Combine(_directory, key + AudioSuffix);

    private string MetaPath(string key) => Path.Combine(_directory, key + MetaSuffix);

    /// <summary>键 = 文本 + 语速 + 音色 + 后端，避免换配置后误用旧音频。</summary>
    private string ComputeKey(string text, SynthesisOptions options, SpeechOptions speech)
    {
        var rate = options.Rate > 0 ? options.Rate : speech.Rate;
        var voice = string.IsNullOrWhiteSpace(options.VoiceName) ? speech.VoiceName : options.VoiceName;
        var raw = string.Join('\n',
            text.Trim(),
            rate.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            voice ?? string.Empty,
            EffectiveBackend(options).ToString());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }

    /// <summary>
    /// 本次请求实际生效的后端。单次覆盖优先于已保存配置：
    /// 试听一定要能试不同后端，否则试哪个都是同一段音频。
    /// </summary>
    private SpeechBackendKind EffectiveBackend(SynthesisOptions options) =>
        string.IsNullOrWhiteSpace(options.Backend)
            ? _backend()
            : SpeechBackend.Parse(options.Backend);
}
