using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>
/// MP3→WAV 转码入口。Windows 走 Media Foundation，其他平台首版不支持返回 null（策划 03 §FR-VOICECACHE-03）。
/// </summary>
internal sealed class Mp3ToWavTranscoder : IMp3ToWavTranscoder
{
    private readonly ILogger? _logger;

    public Mp3ToWavTranscoder(ILogger? logger = null) => _logger = logger;

    public Task<byte[]?> TranscodeAsync(ReadOnlyMemory<byte> mp3, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            _logger?.LogWarning("[TTS] 当前平台不支持 MP3 转码，跳过。");
            return Task.FromResult<byte[]?>(null);
        }

        // 解码是 CPU 密集且走 COM 套件线程，放到线程池避免阻塞播报工作线程。
        return TranscodeWindowsAsync(mp3, cancellationToken);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private Task<byte[]?> TranscodeWindowsAsync(ReadOnlyMemory<byte> mp3, CancellationToken cancellationToken)
    {
        return Task.Run(() => new MediaFoundationMp3Transcoder(_logger).Transcode(mp3), cancellationToken);
    }
}
