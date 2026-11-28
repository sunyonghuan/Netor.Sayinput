using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Infrastructure.Speech;

internal interface IWavePlayback
{
    Task PlayAsync(ReadOnlyMemory<byte> wav, CancellationToken cancellationToken);
}

/// <summary>
/// 播放 PCM WAV。Windows 走波形设备，macOS 用 afplay，Linux 依次尝试 paplay 和 aplay。
/// 停止时取消当前播放。不做队列，也不通知回声抑制。
/// </summary>
internal sealed class PlatformAudioPlayer : IAudioPlayer
{
    private readonly IWavePlayback _playback;
    private readonly object _gate = new();
    private CancellationTokenSource? _current;
    private int _playing;

    public PlatformAudioPlayer(IWavePlayback? playback = null)
    {
        _playback = playback ?? PlatformWavePlayback.Instance;
    }

    public bool IsPlaying => Volatile.Read(ref _playing) == 1;

    public async Task PlayAsync(SynthesizedAudio audio, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audio);
        if (audio.Format != AudioFormat.WavPcm16 || !WavPcm.TryParse(audio.Data.Span, out _))
            return;

        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ReplaceCurrent(linked);
        Volatile.Write(ref _playing, 1);
        try
        {
            await _playback.PlayAsync(audio.Data, linked.Token).ConfigureAwait(false);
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
            return ProcessWavePlayback.PlayAsync(["afplay"], wav, cancellationToken);
        if (OperatingSystem.IsLinux())
            return ProcessWavePlayback.PlayAsync(["paplay", "aplay"], wav, cancellationToken);
        return Task.CompletedTask;
    }
}

internal static class ProcessWavePlayback
{
    public static async Task PlayAsync(
        IReadOnlyList<string> commands,
        ReadOnlyMemory<byte> wav,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(Path.GetTempPath(), "sayinput-play-" + Guid.NewGuid().ToString("N") + ".wav");
        var runner = new ProcessSpeechCommandRunner();
        try
        {
            await File.WriteAllBytesAsync(path, wav.ToArray(), cancellationToken).ConfigureAwait(false);
            foreach (var command in commands)
            {
                var exit = await runner.RunAsync(command, [path], null, null, cancellationToken).ConfigureAwait(false);
                if (exit == 0 || exit != -1)
                    return;
            }
        }
        finally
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
}
