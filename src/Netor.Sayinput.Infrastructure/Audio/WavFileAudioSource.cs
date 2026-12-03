using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 把 16 kHz WAV 当成麦克风：按真实时间节奏推出等长音频块。
/// 这不是设备验证，是「没有麦克风也能验证采集之后的整条链路」——门控、入队、切句、
/// 转写、整理、回填全部走与真实采集完全相同的路径，唯一被替换的是采样来源。
/// </summary>
public sealed class WavFileAudioSource : IAudioSource
{
    /// <summary>与 WASAPI 常见块长一致，VAD 与预录的粒度不变。</summary>
    public const int BlockSamples = 1024;

    /// <summary>回放源对外只有一个固定设备，界面据此不会显示「没有设备」。</summary>
    public const string DeviceId = "wav-replay";

    private readonly float[] _samples;
    private readonly int _sampleRate;
    private readonly TimeSpan _deadlinePadding;
    private readonly object _gate = new();
    private Task? _pump;
    private CancellationTokenSource? _stop;
    private bool _running;
    private bool _disposed;

    public WavFileAudioSource(float[] samples, int sampleRate, TimeSpan? deadlinePadding = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        _samples = samples;
        _sampleRate = sampleRate;
        _deadlinePadding = deadlinePadding ?? TimeSpan.Zero;
    }

    public bool IsRunning
    {
        get { lock (_gate) return _running; }
    }

    public string? ActiveDeviceId
    {
        get { lock (_gate) return _running ? DeviceId : null; }
    }

    public TimeSpan Duration => TimeSpan.FromSeconds(_samples.Length / (double)_sampleRate);

    public IReadOnlyList<AudioDevice> EnumerateDevices() =>
        _running ? [new AudioDevice(DeviceId, "WAV 回放（调试）", true)] : [];

    public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onBlock);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_running)
                return Task.CompletedTask;

            // 回放只用于调试，指定了别的设备就直接拒绝，避免出现「选了设备还在放文件」的假象。
            if (!string.IsNullOrWhiteSpace(deviceId) && !string.Equals(deviceId, DeviceId, StringComparison.Ordinal))
                throw new ArgumentException($"WAV 回放源只接受设备 {DeviceId}，收到 {deviceId}。", nameof(deviceId));

            _stop = new CancellationTokenSource();
            _running = true;
            _pump = Task.Run(() => ReplayAsync(onBlock, _stop.Token));
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        Task? pump;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_running)
                return;
            _running = false;
            _stop?.Cancel();
            pump = _pump;
            _pump = null;
        }

        if (pump is not null)
        {
            try
            {
                await pump.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>按时间轴推进，块长固定，模拟真实采集的节奏；回调返回 false 时停播。</summary>
    private async Task ReplayAsync(Func<AudioBlock, bool> onBlock, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        var emitted = 0;
        try
        {
            while (!ct.IsCancellationRequested && emitted < _samples.Length)
            {
                var count = Math.Min(BlockSamples, _samples.Length - emitted);
                var chunk = new float[count];
                Array.Copy(_samples, emitted, chunk, 0, count);
                emitted += count;

                var due = started + TimeSpan.FromSeconds(emitted / (double)_sampleRate) + _deadlinePadding;
                var wait = due - DateTimeOffset.UtcNow;
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, ct).ConfigureAwait(false);

                if (!onBlock(new AudioBlock(chunk, _sampleRate, DateTimeOffset.UtcNow)))
                    return;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            lock (_gate)
            {
                _running = false;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? pump;
        lock (_gate)
        {
            if (_disposed)
                return;
            // 先停流再标记已释放：标记之后再调 StopAsync 会被自己的快检当作已释放。
            _disposed = true;
            _running = false;
            _stop?.Cancel();
            pump = _pump;
            _pump = null;
        }

        if (pump is not null)
        {
            try
            {
                await pump.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
