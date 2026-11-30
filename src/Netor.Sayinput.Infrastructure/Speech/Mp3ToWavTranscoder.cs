using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>
/// MP3→WAV 转码入口（策划 03 §FR-VOICECACHE-03）。
/// Windows 走 Media Foundation；macOS 用系统 afconvert；Linux 需要 ffmpeg。
/// 都没有时返回 null，由调用方记日志跳过，不抛异常。
/// </summary>
internal sealed class Mp3ToWavTranscoder : IMp3ToWavTranscoder
{
    private readonly ILogger? _logger;
    private readonly ISpeechCommandRunner? _commands;

    public Mp3ToWavTranscoder(ILogger? logger = null, ISpeechCommandRunner? commands = null)
    {
        _logger = logger;
        _commands = commands;
    }

    public Task<byte[]?> TranscodeAsync(ReadOnlyMemory<byte> mp3, CancellationToken cancellationToken)
    {
        if (mp3.IsEmpty)
            return Task.FromResult<byte[]?>(null);

        if (OperatingSystem.IsWindows())
        {
            // 解码是 CPU 密集且走 COM 套件线程，放到线程池避免阻塞播报工作线程。
            return TranscodeWindowsAsync(mp3, cancellationToken);
        }

        return TranscodeWithExternalToolAsync(mp3, cancellationToken);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private Task<byte[]?> TranscodeWindowsAsync(ReadOnlyMemory<byte> mp3, CancellationToken cancellationToken) =>
        Task.Run(() => new MediaFoundationMp3Transcoder(_logger).Transcode(mp3), cancellationToken);

    /// <summary>
    /// macOS 用自带的 afconvert，Linux 用 ffmpeg。工具不存在时返回 null 而不是抛异常，
    /// 因为首版并不要求每个平台都必须能播 MP3。
    /// </summary>
    private async Task<byte[]?> TranscodeWithExternalToolAsync(
        ReadOnlyMemory<byte> mp3,
        CancellationToken cancellationToken)
    {
        var runner = _commands ?? new ProcessSpeechCommandRunner();
        var stamp = Guid.NewGuid().ToString("N");
        var mp3Path = Path.Combine(Path.GetTempPath(), $"sayinput-src-{stamp}.mp3");
        var wavPath = Path.Combine(Path.GetTempPath(), $"sayinput-out-{stamp}.wav");
        try
        {
            await File.WriteAllBytesAsync(mp3Path, mp3.ToArray(), cancellationToken).ConfigureAwait(false);

            foreach (var (fileName, arguments) in Commands(mp3Path, wavPath))
            {
                var exit = await runner
                    .RunAsync(fileName, arguments, null, null, cancellationToken)
                    .ConfigureAwait(false);
                if (exit != 0)
                    continue;

                if (!File.Exists(wavPath))
                    continue;

                var wav = await File.ReadAllBytesAsync(wavPath, cancellationToken).ConfigureAwait(false);
                if (wav.Length == 0 || !WavPcm.TryParse(wav, out _))
                    continue;

                _logger?.LogInformation(
                    "[TTS] MP3 转码完成（{Tool}）: {In} 字节 → WAV {Out} 字节",
                    fileName,
                    mp3.Length,
                    wav.Length);
                return wav;
            }

            _logger?.LogWarning("[TTS] 当前平台没有可用的 MP3 转码工具，跳过本次播报。");
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "[TTS] MP3 外部转码失败。");
            return null;
        }
        finally
        {
            TryDelete(mp3Path);
            TryDelete(wavPath);
        }
    }

    private static IEnumerable<(string FileName, string[] Arguments)> Commands(string input, string output)
    {
        if (OperatingSystem.IsMacOS())
        {
            yield return ("afconvert", ["-f", "WAVE", "-d", "LEI16@16000", "-c", "1", input, output]);
            yield break;
        }

        yield return ("ffmpeg", ["-y", "-loglevel", "error", "-i", input, "-ac", "1", "-ar", "16000", "-acodec", "pcm_s16le", output]);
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
}
