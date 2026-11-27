using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 可注入的采集源。不打开真实设备，供队列、门控和设备切换做确定性测试。
/// 真实平台采集另由对应适配实现，本类不是设备验证。
/// </summary>
public sealed class PushAudioSource : IAudioSource
{
    private readonly object _gate = new();
    private readonly List<AudioDevice> _devices = [];
    private Func<AudioBlock, bool>? _onBlock;
    private string? _activeDeviceId;
    private bool _running;
    private bool _disposed;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _running;
        }
    }

    public string? ActiveDeviceId
    {
        get
        {
            lock (_gate)
                return _activeDeviceId;
        }
    }

    public void SetDevices(IReadOnlyList<AudioDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        lock (_gate)
        {
            ThrowIfDisposed();
            _devices.Clear();
            _devices.AddRange(devices);
        }
    }

    public IReadOnlyList<AudioDevice> EnumerateDevices()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return _devices.ToArray();
        }
    }

    public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onBlock);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ThrowIfDisposed();
            _onBlock = onBlock;
            _activeDeviceId = deviceId;
            _running = true;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ThrowIfDisposed();
            _running = false;
            _onBlock = null;
        }

        return Task.CompletedTask;
    }

    /// <summary>模拟回调线程推入一块。未运行时丢弃并返回 false。</summary>
    public bool Push(AudioBlock block)
    {
        Func<AudioBlock, bool>? callback;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_running)
                return false;
            callback = _onBlock;
        }

        return callback?.Invoke(block) ?? false;
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposed = true;
            _running = false;
            _onBlock = null;
        }

        return ValueTask.CompletedTask;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
