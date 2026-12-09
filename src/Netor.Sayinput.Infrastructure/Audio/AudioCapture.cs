using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 采集编排：回声门控、PTT 门控、预录、设备切换与有界入队。回调路径只做这些事（02 §6.1 T1、03 §8.1、§8.3、§13.2）。
/// 不切句、不写日志。唤醒旁路打开且注入了检测器时，额外调用 Accept，命中后非阻塞投递事件。
/// </summary>
public sealed class AudioCapture : IAudioCapture
{
    private readonly IAudioSource _source;
    private readonly AudioBlockQueue _queue;
    private readonly IPrerollBuffer? _preroll;
    private readonly IEchoGuard? _echo;
    private readonly IWakeWordSpotter? _wake;
    private readonly IStreamingAudioTap? _streaming;
    private readonly IPipelineEventIngress? _events;
    private readonly Func<bool>? _modelLoaded;
    private readonly object _gate = new();
    private string? _deviceId;
    private int _pttGate;
    private int _keywordSpottingEnabled;
    private int _continuousUplink;
    private int _prependPending = 1;
    private int _disposed;
    private long _callbackCount;

    public AudioCapture(IAudioSource source, AudioOptions? options = null)
        : this(source, new AudioBlockQueue(NormalizeCapacity(options)))
    {
    }

    public AudioCapture(
        IAudioSource source,
        AudioBlockQueue queue,
        string? deviceId = null,
        IPrerollBuffer? preroll = null,
        IEchoGuard? echo = null,
        IWakeWordSpotter? wake = null,
        IPipelineEventIngress? events = null,
        Func<bool>? modelLoaded = null,
        IStreamingAudioTap? streaming = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(queue);
        _source = source;
        _queue = queue;
        _preroll = preroll;
        _echo = echo;
        _wake = wake;
        _streaming = streaming;
        _events = events;
        _modelLoaded = modelLoaded;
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

    public bool ContinuousUplinkEnabled
    {
        get => Volatile.Read(ref _continuousUplink) != 0;
        set => Volatile.Write(ref _continuousUplink, value ? 1 : 0);
    }

    public IAudioBlockQueue Queue => _queue;

    public long DroppedCount => _queue.DroppedCount;

    /// <summary>
    /// 采集回调累计进入次数（含被门控或回声丢掉的块）。这是「设备是否在出声」的唯一依据：
    /// 队列为空只能说明暂时没有可用音频，不能说明设备死了——PTT 期间队列被快速抽干，
    /// 用队列空来判断假死会把正常录音当成故障并重启采集（03 §8、FR-AUDIO-09）。
    /// </summary>
    public long CallbackCount => Interlocked.Read(ref _callbackCount);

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
        // 先计数：设备活着的证据比是否被门控更早、更可靠。
        Interlocked.Increment(ref _callbackCount);

        if (_echo?.IsMutedAt(block.CapturedAt) == true)
            return false;

        var ptt = Volatile.Read(ref _pttGate) != 0;
        var spotting = Volatile.Read(ref _keywordSpottingEnabled) != 0;
        var uplink = Volatile.Read(ref _continuousUplink) != 0;
        if (!ptt && !spotting)
        {
            WritePreroll(block);
            if (uplink)
                TapStreaming(block);
            return false;
        }

        if (ptt && _preroll is not null && Interlocked.Exchange(ref _prependPending, 0) == 1)
            EnqueuePreroll(block);

        if (!ptt)
            _preroll?.Clear();

        _queue.TryWrite(block);
        if (spotting)
            ReportWake(block);

        // 流式旁路：PTT 期间同时给实时转写一份。放在入队之后，保证即使旁路抛错
        // 也不影响 VAD 链路——面板上的草稿是附加信息，不能拖垮正式识别。
        if (ptt || uplink)
            TapStreaming(block);

        return true;
    }

    private void TapStreaming(AudioBlock block)
    {
        if (_streaming is null || block.Samples.IsEmpty)
            return;

        try
        {
            _streaming.Accept(block.Samples.Span, block.SampleRate);
        }
        catch
        {
            // 回调路径不写日志、不抛错（02 §6.1）。丢一块只是少几个字，
            // 不影响终稿：那段音频仍然完整地进了 VAD 队列。
        }
    }

    private void ReportWake(AudioBlock block)
    {
        if (_wake is null || block.Samples.IsEmpty)
            return;

        string? word;
        try
        {
            word = _wake.Accept(block.Samples.Span, block.SampleRate);
        }
        catch
        {
            return;
        }

        if (word is null)
            return;

        var loaded = false;
        try
        {
            loaded = _modelLoaded?.Invoke() == true;
        }
        catch
        {
            loaded = false;
        }

        try
        {
            _events?.TryPost(new WakeWordDetectedEvent(word, loaded));
        }
        catch
        {
            // 投递失败不中断采集。
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _source.DisposeAsync().ConfigureAwait(false);

        // 先停采集再释放检测器，避免 Accept 与 Dispose 并发。
        // 检测器由本类独占持有，Dispose 幂等，容器另行释放也不会出错。
        _wake?.Dispose();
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
