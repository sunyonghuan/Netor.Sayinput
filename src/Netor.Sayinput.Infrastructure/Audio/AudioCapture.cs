using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 采集编排：回声门控、PTT 门控、预录、设备切换与有界入队。回调路径只做这些事（02 §6.1 T1、03 §8.1、§8.3、§13.2）。
/// 不切句、不投递 PipelineEvent、不写日志。
/// </summary>
public sealed class AudioCapture : IAudioCapture
{
    private readonly IAudioSource _source;
    private readonly AudioBlockQueue _queue;
    private readonly IPrerollBuffer? _preroll;
    private readonly IEchoGuard? _echo;
    private readonly object _gate = new();
    private string? _deviceId;
    private int _pttGate;
    private int _keywordSpottingEnabled;
    private int _prependPending = 1;
    private int _disposed;

    public AudioCapture(IAudioSource source, AudioOptions? options = null)
        : this(source, new AudioBlockQueue(NormalizeCapacity(options)))
    {
    }

    public AudioCapture(
        IAudioSource source,
        AudioBlockQueue queue,
        string? deviceId = null,
        IPrerollBuffer? preroll = null,
        IEchoGuard? echo = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(queue);
        _source = source;
        _queue = queue;
        _preroll = preroll;
        _echo = echo;
        _deviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;
    }

    public bool IsRunning => _source.IsRunning;

    public bool PttGate
    {
        get => Volatile.Read(ref _pttGate) != 0;
        set
        {
            Volatile.Write(ref _pttGate, value ? 1 : 0);
            if (!value)
                Volatile.Write(ref _prependPending, 1);
        }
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

    /// <summary>
    /// 回调入口。回声静音期直接丢弃，不写预录、不入队。
    /// 门控和唤醒都关闭时只写入预录。PTT 从关到开的第一块，先前置预录，再入队当前块。
    /// </summary>
    internal bool Accept(AudioBlock block)
    {
        if (_echo?.IsMutedAt(block.CapturedAt) == true)
            return false;

        var ptt = Volatile.Read(ref _pttGate) != 0;
        var spotting = Volatile.Read(ref _keywordSpottingEnabled) != 0;
        if (!ptt && !spotting)
        {
            WritePreroll(block);
            return false;
        }

        if (ptt && _preroll is not null && Interlocked.Exchange(ref _prependPending, 0) == 1)
            EnqueuePreroll(block);

        if (!ptt)
            _preroll?.Clear();

        _queue.TryWrite(block);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _source.DisposeAsync().ConfigureAwait(false);
    }

    private void WritePreroll(AudioBlock block)
    {
        if (_preroll is null || block.Samples.IsEmpty)
            return;

        _preroll.Write(block.Samples.Span);
    }

    private void EnqueuePreroll(AudioBlock block)
    {
        var snapshot = _preroll!.Snapshot();
        _preroll.Clear();
        if (snapshot.IsEmpty)
            return;

        var capturedAt = block.CapturedAt;
        if (block.SampleRate > 0)
            capturedAt -= TimeSpan.FromSeconds(snapshot.Length / (double)block.SampleRate);

        _queue.TryWrite(new AudioBlock(snapshot, block.SampleRate, capturedAt));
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
