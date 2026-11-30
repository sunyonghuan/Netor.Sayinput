using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Infrastructure.Speech;

internal interface IWavePlayback
{
    Task PlayAsync(ReadOnlyMemory<byte> wav, CancellationToken cancellationToken);
}

/// <summary>
/// 播放合成结果。WAV 走波形设备；MP3 在 Windows 上先转 WAV，
/// 其他平台直接交给系统播放器（FR-TTS-04、策划 01 §播放）。
/// 停止时取消当前播放。不做队列，也不通知回声抑制。
/// </summary>
internal sealed class PlatformAudioPlayer : IAudioPlayer
{
    private readonly IWavePlayback _playback;
    private readonly IMp3ToWavTranscoder _transcoder;
    private readonly ILogger? _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _current;
    private int _playing;

    public PlatformAudioPlayer(
        IMp3ToWavTranscoder transcoder,
        IWavePlayback? playback = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(transcoder);
        _transcoder = transcoder;
        _playback = playback ?? PlatformWavePlayback.Instance;
        _logger = logger;
    }

    public bool IsPlaying => Volatile.Read(ref _playing) == 1;

    public async Task PlayAsync(SynthesizedAudio audio, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audio);

        var playable = await ToPlayableAsync(audio, cancellationToken).ConfigureAwait(false);
        if (playable is null)
        {
            _logger?.LogWarning("[TTS] 音频格式 {Format} 无法播放，已跳过。", audio.Format);
            return;
        }

        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ReplaceCurrent(linked);
        Volatile.Write(ref _playing, 1);
        try
        {
            await _playback.PlayAsync(playable.Data, linked.Token).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
        }
        finally
        {
            Volatile.Write(ref _playing, 0);
            lock (_gate)
            {
                if (ReferenceEquals(_current, linked))
                    _current = null;
            }

            linked.Dispose();
        }
    }

    public void StopAll()
    {
        CancellationTokenSource? current;
        lock (_gate)
            current = _current;
        try
        {
            current?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public ValueTask DisposeAsync()
    {
        StopAll();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// MP3 在非 Windows 平台由系统播放器直接解码，避免强制依赖 ffmpeg；
    /// Windows 的波形设备只认 PCM，仍要转码。
    /// </summary>
    private async Task<SynthesizedAudio?> ToPlayableAsync(
        SynthesizedAudio audio,
        CancellationToken cancellationToken)
    {
        if (audio.Format == AudioFormat.WavPcm16)
            return WavPcm.TryParse(audio.Data.Span, out _) ? audio : null;

        if (audio.Format != AudioFormat.Mp3)
            return null;

        if (!OperatingSystem.IsWindows())
            return audio;

        var wav = await _transcoder.TranscodeAsync(audio.Data, cancellationToken).ConfigureAwait(false);
        return wav is null ? null : new SynthesizedAudio(wav, AudioFormat.WavPcm16);
    }

    private void ReplaceCurrent(CancellationTokenSource next)
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            previous = _current;
            _current = next;
        }

        try
        {
            previous?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

internal sealed class PlatformWavePlayback : IWavePlayback
{
    public static readonly PlatformWavePlayback Instance = new();

    public Task PlayAsync(ReadOnlyMemory<byte> wav, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
            return WindowsWaveOut.PlayAsync(wav, cancellationToken);
        if (OperatingSystem.IsMacOS())
            return ProcessAudioPlayback.PlayAsync(["afplay"], wav, "mp3", cancellationToken);
        if (OperatingSystem.IsLinux())
            return ProcessAudioPlayback.PlayAsync(["paplay", "aplay", "ffplay"], wav, "mp3", cancellationToken);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 把音频写进临时文件交给系统播放器。扩展名按内容判断：
/// WAV 用 .wav，其他用调用方给的扩展名，避免播放器因后缀不符拒绝。
/// </summary>
internal static class ProcessAudioPlayback
{
    public static async Task PlayAsync(
        IReadOnlyList<string> commands,
        ReadOnlyMemory<byte> audio,
        string alternateExtension,
        CancellationToken cancellationToken)
    {
        var runner = new ProcessSpeechCommandRunner();
        var isWav = AudioLooksLikeWav(audio.Span);
        var path = Path.Combine(
            Path.GetTempPath(),
            "sayinput-play-" + Guid.NewGuid().ToString("N") + (isWav ? ".wav" : "." + alternateExtension));
        try
        {
            await File.WriteAllBytesAsync(path, audio.ToArray(), cancellationToken).ConfigureAwait(false);
            foreach (var command in commands)
            {
                var exit = await runner.RunAsync(command, [path], null, null, cancellationToken).ConfigureAwait(false);
                // -1 表示命令不存在，才继续试下一个；其他退出码代表该播放器已处理过。
                if (exit != -1)
                    return;
            }
        }
        finally
        {
            TryDelete(path);
        }
    }

    private static bool AudioLooksLikeWav(ReadOnlySpan<byte> data) =>
        data.Length >= 12 && data.StartsWith("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WAVE"u8);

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
