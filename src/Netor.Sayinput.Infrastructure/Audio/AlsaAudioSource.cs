using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>Linux ALSA 采集。打不开设备时启动失败，由上层走复制降级之外的麦克风失败提示。</summary>
public sealed partial class AlsaAudioSource : IAudioSource
{
    private const int Capture = 1;
    private const int S16Le = 2;
    private const int Interleaved = 3;
    private readonly object _gate = new();
    private readonly ILogger<AlsaAudioSource> _logger;
    private CancellationTokenSource? _stop;
    private Thread? _thread;
    private bool _running;
    private string? _deviceId;

    public AlsaAudioSource(ILogger<AlsaAudioSource>? logger = null)
    {
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AlsaAudioSource>.Instance;
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _running;
            }
        }
    }

    public string? ActiveDeviceId
    {
        get
        {
            lock (_gate)
            {
                return _deviceId;
            }
        }
    }

    public IReadOnlyList<AudioDevice> EnumerateDevices() =>
        [new AudioDevice("default", "default", true)];

    public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onBlock);
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("ALSA 只在 Linux 上可用。");
        }

        var name = string.IsNullOrWhiteSpace(deviceId) ? "default" : deviceId;
        var opened = snd_pcm_open(out var pcm, name, Capture, 0);
        if (opened < 0 || pcm == 0)
        {
            throw new InvalidOperationException("ALSA 打不开采集设备。");
        }

        var configured = snd_pcm_set_params(pcm, S16Le, Interleaved, 1, 16000, 1, 20000);
        if (configured < 0)
        {
            snd_pcm_close(pcm);
            throw new InvalidOperationException("ALSA 无法设置为 16 kHz 单声道。");
        }

        lock (_gate)
        {
            if (_running)
            {
                snd_pcm_close(pcm);
                return Task.CompletedTask;
            }

            _stop = new CancellationTokenSource();
            _deviceId = name;
            _running = true;
            var token = _stop.Token;
            _thread = new Thread(() => Loop(pcm, onBlock, token)) { IsBackground = true, Name = "sayinput-alsa" };
            _thread.Start();
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        Thread? thread;
        lock (_gate)
        {
            _stop?.Cancel();
            thread = _thread;
            _running = false;
        }

        thread?.Join(TimeSpan.FromSeconds(2));
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        StopAsync(CancellationToken.None);
        return ValueTask.CompletedTask;
    }

    private void Loop(nint pcm, Func<AudioBlock, bool> onBlock, CancellationToken stop)
    {
        var bytes = new byte[640];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var read = snd_pcm_readi(pcm, handle.AddrOfPinnedObject(), 320);
                if (read <= 0)
                {
                    Thread.Sleep(5);
                    continue;
                }

                var samples = new float[read];
                for (var i = 0; i < read; i++)
                {
                    var value = BitConverter.ToInt16(bytes, i * 2);
                    samples[i] = value / 32768f;
                }

                onBlock(new AudioBlock(samples, 16000, DateTimeOffset.UtcNow));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ALSA 采集线程异常退出。");
        }
        finally
        {
            handle.Free();
            snd_pcm_close(pcm);
            lock (_gate)
            {
                _running = false;
            }
        }
    }

    [LibraryImport("libasound.so.2", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int snd_pcm_open(out nint pcm, string name, int stream, int mode);

    [LibraryImport("libasound.so.2")]
    private static partial int snd_pcm_set_params(
        nint pcm,
        int format,
        int access,
        uint channels,
        uint rate,
        int softResample,
        uint latency);

    [LibraryImport("libasound.so.2")]
    private static partial int snd_pcm_readi(nint pcm, nint buffer, ulong frames);

    [LibraryImport("libasound.so.2")]
    private static partial int snd_pcm_close(nint pcm);
}
