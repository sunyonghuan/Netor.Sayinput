namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// 本地播放 sink 抽象：接收 24kHz 单声道 S16LE PCM 并送入本机播放设备。
/// </summary>
public interface IPlaybackSink : IDisposable
{
    /// <summary>当前环境是否具备可用的播放能力；false 时 <see cref="Play"/>/<see cref="Reset"/> 均为空操作。</summary>
    bool IsSupported { get; }

    /// <summary>实际播放设备友好名；无播放能力时为空字符串，设备名取不到时为 "default"。</summary>
    string DeviceName { get; }

    /// <summary>设备实际采样率（Hz）；无播放能力或初始化失败时为 0。</summary>
    int PlaybackSampleRate { get; }

    /// <summary>Play 成功提交（ReleaseBuffer 成功）后累加的设备帧数；Reset 不清零。</summary>
    long PlayedFrames { get; }

    /// <summary>Play 内因缓冲不足或 GetBuffer 失败而丢弃的次数累加。</summary>
    long DroppedFrames { get; }

    /// <summary>写入一段 24kHz 单声道 S16LE PCM；按设备剩余容量分段提交，返回实际提交到设备缓冲的源字节数，未提交返回 0。</summary>
    int Play(ReadOnlySpan<byte> pcm24);

    /// <summary>清空设备待播缓冲（打断当前播报用）。</summary>
    void Reset();
}

/// <summary>本地播放 sink 工厂。</summary>
public static class LocalPlayback
{
    /// <summary>
    /// 创建播放 sink：Windows 上尝试 WASAPI render（初始化失败不抛异常，仅
    /// <see cref="IPlaybackSink.IsSupported"/>=false）；其余平台返回空实现降级。
    /// </summary>
    public static IPlaybackSink Create()
        => OperatingSystem.IsWindows() ? new WasapiRenderSink() : new UnsupportedPlaybackSink();
}

/// <summary>非 Windows 平台的降级实现：全部空操作，永不抛异常。</summary>
internal sealed class UnsupportedPlaybackSink : IPlaybackSink
{
    /// <inheritdoc />
    public bool IsSupported => false;

    /// <inheritdoc />
    public string DeviceName => "";

    /// <inheritdoc />
    public int PlaybackSampleRate => 0;

    /// <inheritdoc />
    public long PlayedFrames => 0;

    /// <inheritdoc />
    public long DroppedFrames => 0;

    /// <summary>无播放设备，恒为 0。</summary>
    public int Play(ReadOnlySpan<byte> pcm24) => 0;

    /// <inheritdoc />
    public void Reset()
    {
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}

/// <summary>
/// Windows 共享模式 WASAPI render 播放 sink，经 <see cref="PlaybackInterop"/> 手工 vtable 调用。
/// 构造全程 try/catch：任何失败只置 <see cref="IsSupported"/>=false 并释放已取指针，不向外抛。
/// </summary>
internal sealed unsafe class WasapiRenderSink : IPlaybackSink
{
    private nint _client;
    private nint _render;
    private uint _capacity;
    private int _channels = 1;
    private int _rate = 24000;
    private int _bits = 16;
    private bool _floating;
    private bool _supported;
    private bool _disposed;
    private string _deviceName = "default";
    private long _playedFrames;
    private long _droppedFrames;

    /// <summary>单次 <see cref="Play"/> 内缓冲不足的累计等待计时；每次 Play 重新开始，块间不累计。</summary>
    private System.Diagnostics.Stopwatch? _starvationWatch;

    /// <summary>构造即尝试打开默认 render 端点；失败静默降级。</summary>
    public WasapiRenderSink()
    {
        nint enumerator = 0;
        nint device = 0;
        nint client = 0;
        nint render = 0;
        nint mixPtr = 0;
        try
        {
            enumerator = PlaybackInterop.CreateDeviceEnumerator();
            PlaybackInterop.ThrowOnFailure(PlaybackInterop.GetDefaultAudioEndpoint(
                enumerator, PlaybackInterop.DataFlowRender, PlaybackInterop.RoleConsole, out device));
            PlaybackInterop.ThrowOnFailure(PlaybackInterop.Activate(
                device, PlaybackInterop.IidAudioClient, PlaybackInterop.ClsCtxInProcServer, out client));

            // 首选直接以 24kHz 单声道 S16LE 初始化，共享模式下由系统重采样。
            var pcm = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = 1,
                nSamplesPerSec = 24000,
                nBlockAlign = 2,
                wBitsPerSample = 16,
                nAvgBytesPerSec = 48000,
                cbSize = 0,
            };
            var hr = PlaybackInterop.AudioClient.Initialize(
                client, PlaybackInterop.ShareModeShared, 0, PlaybackInterop.BufferDurationHns, 0, (nint)(&pcm), Guid.Empty);
            if (hr == PlaybackInterop.AudclntEUnsupportedFormat)
            {
                // 设备不接受请求格式：改用设备混合格式重试，并记录格式供 Play 时转换。
                PlaybackInterop.ThrowOnFailure(PlaybackInterop.AudioClient.GetMixFormat(client, out mixPtr));
                var mix = *(WAVEFORMATEX*)mixPtr;
                PlaybackInterop.ThrowOnFailure(PlaybackInterop.AudioClient.Initialize(
                    client, PlaybackInterop.ShareModeShared, 0, PlaybackInterop.BufferDurationHns, 0, mixPtr, Guid.Empty));
                _channels = Math.Max(1, (int)mix.nChannels);
                _rate = mix.nSamplesPerSec < 1 ? 24000 : (int)mix.nSamplesPerSec;
                _bits = mix.wBitsPerSample;
                _floating = mix.wFormatTag == 3 || IsFloatExtensible(mixPtr, mix);
            }
            else
            {
                PlaybackInterop.ThrowOnFailure(hr);
            }

            PlaybackInterop.ThrowOnFailure(PlaybackInterop.AudioClient.GetServiceForRender(
                client, PlaybackInterop.IidAudioRenderClient, out render));
            PlaybackInterop.ThrowOnFailure(PlaybackInterop.AudioClient.GetBufferSize(client, out var capacity));
            PlaybackInterop.ThrowOnFailure(PlaybackInterop.AudioClient.Start(client));

            // 构造成功后读取设备友好名；读取内部全程不抛，取不到回退 "default"。
            _deviceName = PlaybackInterop.TryGetDeviceFriendlyName(device) ?? "default";

            _client = client;
            _render = render;
            _capacity = capacity;
            _supported = true;
            client = 0;
            render = 0;
        }
        catch
        {
            // 初始化失败不向外抛：释放已取得的接口指针，保持 IsSupported=false。
            _supported = false;
        }
        finally
        {
            PlaybackInterop.Release(render);
            PlaybackInterop.Release(client);
            PlaybackInterop.Release(device);
            PlaybackInterop.Release(enumerator);
            if (mixPtr != 0)
            {
                System.Runtime.InteropServices.Marshal.FreeCoTaskMem(mixPtr);
            }
        }
    }

    /// <inheritdoc />
    public bool IsSupported => _supported && !_disposed;

    /// <inheritdoc />
    public string DeviceName => _deviceName;

    /// <inheritdoc />
    public int PlaybackSampleRate => _supported ? _rate : 0;

    /// <inheritdoc />
    public long PlayedFrames => _playedFrames;

    /// <inheritdoc />
    public long DroppedFrames => _droppedFrames;

    /// <inheritdoc />
    public int Play(ReadOnlySpan<byte> pcm24)
    {
        if (!IsSupported || pcm24.Length < 2)
        {
            return 0;
        }

        var submittedBytes = 0;
        _starvationWatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var offset = 0;
            while (offset < pcm24.Length)
            {
                if (PlaybackInterop.AudioClient.GetCurrentPadding(_client, out var padding) < 0)
                {
                    // 查询失败属真实错误，无法判断剩余空间：放弃剩余部分。
                    _droppedFrames++;
                    break;
                }

                // 缓冲剩余空间不足以再写入任何一帧：短等后重试，直到整块提交完毕或超过有界超时。
                // 原实现在缓冲满时直接 break 并丢弃本块剩余音频，是下行播放丢帧的直接原因。
                var remainingFrames = padding >= _capacity ? 0 : (int)(_capacity - padding);
                var sliceBytes = remainingFrames > 0
                    ? PlaybackPlan.PlanSlice(pcm24.Length - offset, remainingFrames, FrameBytes(), _rate)
                    : 0;
                if (sliceBytes <= 0)
                {
                    if (WaitForBufferSpace())
                    {
                        continue;
                    }

                    // 超时：设备持续不消费，放弃本块剩余部分并计丢弃。
                    _droppedFrames++;
                    break;
                }

                var outFrames = PlaybackPlan.ToDeviceFrames(sliceBytes, _rate);
                if (outFrames <= 0)
                {
                    _droppedFrames++;
                    break;
                }

                if (PlaybackInterop.RenderClient.GetBuffer(_render, (uint)outFrames, out var data) < 0 || data == 0)
                {
                    _droppedFrames++;
                    break;
                }

                fixed (byte* source = pcm24)
                {
                    Convert((short*)(source + offset), sliceBytes / 2, data, outFrames);
                }

                if (PlaybackInterop.RenderClient.ReleaseBuffer(_render, (uint)outFrames) < 0)
                {
                    _droppedFrames++;
                    break;
                }

                _playedFrames += outFrames;
                submittedBytes += sliceBytes;
                offset += sliceBytes;
            }
        }
        catch
        {
            // 播放路径任何失败都静默降级：返回已提交字节数，不影响会话。
        }

        return submittedBytes;
    }

    /// <summary>
    /// 设备缓冲写满时短暂等待后重试，直到整块提交完毕或超过
    /// <see cref="PlaybackPlan.BufferStarvationTimeoutMs"/>（有界阻塞，不会无限等待）。
    /// 是否继续等待的判定由 <see cref="PlaybackPlan.ShouldWaitForBufferSpace"/> 承担，便于单元测试。
    /// </summary>
    /// <returns>true 表示已等待一段时间，可重试写入；false 表示已达超时上限，应放弃剩余部分。</returns>
    private bool WaitForBufferSpace()
    {
        _starvationWatch ??= System.Diagnostics.Stopwatch.StartNew();
        if (!PlaybackPlan.ShouldWaitForBufferSpace(_starvationWatch.ElapsedMilliseconds))
        {
            return false;
        }

        Thread.Sleep(PlaybackPlan.BufferStarvationRetryDelayMs);
        return true;
    }

    /// <inheritdoc />
    public void Reset()
    {
        if (!IsSupported)
        {
            return;
        }

        try
        {
            _ = PlaybackInterop.AudioClient.Stop(_client);
            _ = PlaybackInterop.AudioClient.Reset(_client);
            _ = PlaybackInterop.AudioClient.Start(_client);
        }
        catch
        {
            // 打断失败静默忽略。
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (_client != 0)
            {
                _ = PlaybackInterop.AudioClient.Stop(_client);
            }
        }
        catch
        {
            // 停止失败不影响释放。
        }
        finally
        {
            PlaybackInterop.Release(_render);
            PlaybackInterop.Release(_client);
            _render = 0;
            _client = 0;
        }
    }

    /// <summary>设备每帧字节数：每次取样字节 × 声道数。</summary>
    private int FrameBytes() => Math.Max(2, _bits / 8) * _channels;

    /// <summary>
    /// 把 24kHz 单声道 S16 输入转换写入设备缓冲：采样率不同时按简单线性插值，
    /// 多声道逐声道复制，float32 格式按 /32768f 归一化。
    /// </summary>
    private void Convert(short* source, int inFrames, nint data, int outFrames)
    {
        var bytesPerSample = Math.Max(2, _bits / 8);
        var frameBytes = bytesPerSample * _channels;
        var step = 24000.0 / _rate;
        for (var i = 0; i < outFrames; i++)
        {
            // 线性插值取源采样位置；末尾夹取到最后一个有效采样。
            var pos = i * step;
            var i0 = (int)pos;
            if (i0 >= inFrames)
            {
                i0 = inFrames - 1;
            }

            var i1 = Math.Min(i0 + 1, inFrames - 1);
            var frac = (float)(pos - i0);
            var sample = source[i0] + ((source[i1] - source[i0]) * frac);
            var target = data + (i * frameBytes);
            for (var channel = 0; channel < _channels; channel++)
            {
                var address = target + (channel * bytesPerSample);
                if (_floating && bytesPerSample == 4)
                {
                    *(float*)address = sample / 32768f;
                }
                else if (bytesPerSample == 4)
                {
                    *(int*)address = (int)Math.Clamp(sample, short.MinValue, short.MaxValue) * 65536;
                }
                else
                {
                    *(short*)address = (short)Math.Clamp(sample, short.MinValue, short.MaxValue);
                }
            }
        }
    }

    /// <summary>判定 WAVE_FORMAT_EXTENSIBLE 的实际子类型是否为 IEEE float32（参照 WasapiCaptureSession 写法）。</summary>
    private static bool IsFloatExtensible(nint formatPtr, WAVEFORMATEX format)
    {
        if (format.wFormatTag != 0xFFFE || format.cbSize < 22)
        {
            return false;
        }

        var sub = *(Guid*)(formatPtr + 24);
        return sub == PlaybackInterop.SubTypeIeeeFloat;
    }
}