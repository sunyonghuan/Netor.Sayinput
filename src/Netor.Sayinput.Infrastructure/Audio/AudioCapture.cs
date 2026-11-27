using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 采集编排：门控、设备切换与有界入队。回调路径只做门控判断和 TryWrite（02 §6.1 T1、03 §8.1）。
/// 不切句、不投递 PipelineEvent、不写日志。
/// </summary>
public sealed class AudioCapture : IAudioCapture
{
    private readonly IAudioSource _source;
    private readonly AudioBlockQueue _queue;
    private readonly object _gate = new();
    private string? _deviceId;
    private int _pttGate;
    private int _keywordSpottingEnabled;
    private int _disposed;

    public AudioCapture(IAudioSource source, AudioOptions? options = null)
        : this(source, new AudioBlockQueue(NormalizeCapacity(options)))
    {
    }

    public AudioCapture(IAudioSource source, AudioBlockQueue queue, string? deviceId = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(queue);
        _source = source;
        _queue = queue;
        _deviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;
    }

    public bool IsRunning => _source.IsRunning;

    public bool PttGate
    {
        get => Volatile.Read(ref _pttGate) != 0;
        set => Volatile.Write(ref _pttGate, value ? 1 : 0);
    }

    public bool KeywordSpottingEnabled
    {
        get => Volatile.Read(ref _keywordSpottingEnabled) != 0;
        set => Volatile.Write(ref _keywordSpottingEnabled, value ? 1 : 0);
    }

    public IAudioBlockQueue Queue => _queue;

    public long DroppedCount => _queue.DroppedCount;

    public IReadOnlyList<AudioDevice> EnumerateDevices() => _source.EnumerateDevices();

    public Task StartAsync(CancellationToken ct)
    {
        ThrowIfDisposed();
        return _source.StartAsync(CurrentDeviceId(), Accept, ct);
    }

    public Task StopAsync(CancellationToken ct)
    {
        ThrowIfDisposed();
        return _source.StopAsync(ct);
    }

    public async Task SwitchDeviceAsync(string? deviceId, CancellationToken ct)
    {
        ThrowIfDisposed();
        var normalized = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;
        var restart = IsRunning;
        if (restart)
            await StopAsync(ct).ConfigureAwait(false);

        lock (_gate)
            _deviceId = normalized;

        if (restart)
            await StartAsync(ct).ConfigureAwait(false);
    }

    /// <summary>回调入口。门控关闭时不入队；返回值只表示是否接受，不表示是否丢旧块。</summary>
    internal bool Accept(AudioBlock block)
    {
        if (Volatile.Read(ref _pttGate) == 0 && Volatile.Read(ref _keywordSpottingEnabled) == 0)
            return false;

        _queue.TryWrite(block);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _source.DisposeAsync().ConfigureAwait(false);
    }

    private string? CurrentDeviceId()
    {
        lock (_gate)
            return _deviceId;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    private static int NormalizeCapacity(AudioOptions? options)
    {
        var capacity = options?.QueueCapacity ?? 256;
        return capacity < 1 ? 256 : capacity;
    }
}
