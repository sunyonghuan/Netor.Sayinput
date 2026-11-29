using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>Windows 共享模式 WASAPI 采集。回调只把 float 块交回，不写日志。</summary>
public sealed class WindowsWasapiAudioSource : IAudioSource
{
    private readonly object _gate = new();
    private readonly ILogger<WindowsWasapiAudioSource> _logger;
    private Thread? _thread;
    private CancellationTokenSource? _stop;
    private string? _activeDeviceId;
    private bool _running;

    public WindowsWasapiAudioSource(ILogger<WindowsWasapiAudioSource>? logger = null)
    {
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<WindowsWasapiAudioSource>.Instance;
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
                return _activeDeviceId;
            }
        }
    }

    public IReadOnlyList<AudioDevice> EnumerateDevices() =>
        OperatingSystem.IsWindows() ? WasapiCaptureSession.Enumerate() : [];

    public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onBlock);
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WASAPI 只在 Windows 上可用。");
        }

        lock (_gate)
        {
            if (_running)
            {
                return Task.CompletedTask;
            }

            _stop = new CancellationTokenSource();
            _activeDeviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;
            var sessionStop = _stop.Token;
            var id = _activeDeviceId;
            _thread = new Thread(() => Run(id, onBlock, sessionStop))
            {
                IsBackground = true,
                Name = "sayinput-wasapi",
            };
            _running = true;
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

        if (thread is not null && thread.IsAlive)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    private void Run(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken stop)
    {
        try
        {
            using var session = WasapiCaptureSession.Open(deviceId);
            _logger.LogInformation("WASAPI 采集会话已打开，设备 {Device}，采样率 {Rate}。", deviceId ?? "(默认)", session.SampleRate);
            var block = new float[Math.Max(1, session.SampleRate / 50)];
            var firstFrame = true;
            while (!stop.IsCancellationRequested)
            {
                var count = session.Read(block, stop);
                if (count <= 0)
                {
                    continue;
                }

                if (firstFrame)
                {
                    firstFrame = false;
                    _logger.LogInformation("WASAPI 首帧已采集，{Count} 采样。", count);
                }

                var copy = new float[count];
                block.AsSpan(0, count).CopyTo(copy);
                onBlock(new AudioBlock(copy, session.SampleRate, DateTimeOffset.UtcNow));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // 设备拔出、COM 异常、独占冲突等非取消异常。记录日志，由 finally 复位 _running，
            // 使 IsRunning 反映真实状态，下次判活可触发自愈重启（FR-AUDIO-09 / 03 §6.1）。
            _logger.LogError(ex, "WASAPI 采集线程异常退出。");
        }
        finally
        {
            lock (_gate)
            {
                _running = false;
            }
        }
    }
}
