using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// Windows 共享模式 WASAPI 采集。回调只把 float 块交回，不写日志。
/// <para>
/// 打开会话放在采集线程上做（COM 对象归属该线程），但 <see cref="StartAsync"/> 会等到
/// 打开结果再返回：设备不存在时调用方拿到 <see cref="AudioDeviceUnavailableException"/>，
/// 而不是「启动成功、线程随后静默退出」——后者会让上层以为在录音（FR-AUDIO-07）。
/// </para>
/// </summary>
public sealed class WindowsWasapiAudioSource : IAudioSource
{
    private readonly object _gate = new();
    private readonly ILogger<WindowsWasapiAudioSource> _logger;
    private Thread? _thread;
    private CancellationTokenSource? _stop;
    private string? _activeDeviceId;
    private TaskCompletionSource<bool>? _opened;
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

    public async Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onBlock);
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WASAPI 只在 Windows 上可用。");
        }

        TaskCompletionSource<bool> opened;
        lock (_gate)
        {
            if (_running)
            {
                return;
            }

            opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _opened = opened;
            _stop = new CancellationTokenSource();
            _activeDeviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;
            var sessionStop = _stop.Token;
            var id = _activeDeviceId;
            _thread = new Thread(() => Run(id, onBlock, sessionStop, opened))
            {
                IsBackground = true,
                Name = "sayinput-wasapi",
            };
            _thread.Start();
        }

        // 打开失败由采集线程把异常交给这里，调用方据此提示「麦克风打不开」，而不是空等。
        await opened.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken ct)
    {
        Thread? thread;
        lock (_gate)
        {
            _stop?.Cancel();
            _stop = null;
            thread = _thread;
            _thread = null;
            _running = false;
            // 还在等打开结果时先取消等待，避免 Stop 卡在未完成的 Task 上。
            _opened?.TrySetCanceled();
            _opened = null;
        }

        if (thread is not null && thread.IsAlive)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    private void Run(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken stop, TaskCompletionSource<bool> opened)
    {
        WasapiCaptureSession? session = null;
        try
        {
            session = WasapiCaptureSession.Open(deviceId);
            _logger.LogInformation("WASAPI 采集会话已打开，设备 {Device}，采样率 {Rate}。", deviceId ?? "(默认)", session.SampleRate);

            lock (_gate)
            {
                // Stop 已经先到：不要再把状态置成运行中，直接收尾。
                if (stop.IsCancellationRequested)
                {
                    opened.TrySetCanceled();
                    return;
                }

                _running = true;
            }

            opened.TrySetResult(true);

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
            opened.TrySetCanceled();
        }
        catch (AudioDeviceUnavailableException ex)
        {
            // 用户可修复：没插麦克风 / 选错设备。用警告级别，不带长堆栈刷屏。
            _logger.LogWarning("WASAPI 无法打开采集设备：{Reason}", ex.Message);
            opened.TrySetException(ex);
        }
        catch (Exception ex)
        {
            // 设备拔出、COM 异常、独占冲突等非取消异常。记录日志，由 finally 复位 _running，
            // 使 IsRunning 反映真实状态，下次判活可触发自愈重启（FR-AUDIO-09 / 03 §6.1）。
            _logger.LogError(ex, "WASAPI 采集线程异常退出。");
            opened.TrySetException(ex);
        }
        finally
        {
            opened.TrySetCanceled();
            session?.Dispose();
            lock (_gate)
            {
                _running = false;
            }
        }
    }
}
