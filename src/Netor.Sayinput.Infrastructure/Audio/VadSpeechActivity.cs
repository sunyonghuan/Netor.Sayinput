using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 本地 Silero VAD 用户语音活动检测（闭环修正 B）：既是 <see cref="IStreamingAudioTap"/>（采集旁路的一路），
/// 也是 <see cref="IUserSpeechActivity"/>（活动信号源）：收到样本即评估，判定为人声就触发
/// <see cref="IUserSpeechActivity.SpeechDetected"/>。
/// </summary>
/// <remarks>
/// <para>接入点：复合流式旁路 <see cref="IStreamingAudioTap"/>。它只在 <c>ContinuousUplinkEnabled</c> 为 true 时收到样本，
/// 与助理上行泵吃同一份采集音频，天然「只在助理会话期间工作」，不需要改采集回调或 PTT 链路。</para>
/// <para>模型：与切句器共用同一份 <c>models/silero_vad.onnx</c> 文件与同一套配置（阈值 / 采样率），
/// 但检测器实例独立——切句器持有的检测器按「VAD 队列消费方」串行调用，旁路若复用会打乱其窗口状态。
/// 检测器在首次收到样本时懒加载并常驻（Silero v5 模型很小），助理会话外没有样本流入自然不耗算力。</para>
/// <para>线程模型：<see cref="Accept"/> 来自音频采集回调线程，内部只做有界累加 + 固定 512 点窗口推理（亚毫秒级），
/// 不写日志、不抛异常；事件回调在采集线程同步执行，订阅方必须非阻塞。</para>
/// <para>不使用反射与动态代码，兼容 Native AOT。</para>
/// </remarks>
public sealed class VadSpeechActivity : IStreamingAudioTap, IUserSpeechActivity, IAsyncDisposable
{
    private const int WindowSize = 512;

    private readonly string? _modelPath;
    private readonly float _threshold;
    private readonly int _sampleRate;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private SileroVoiceActivity? _detector;
    private float[]? _pending;
    private int _pendingCount;
    private int _disposed;

    /// <summary>
    /// 构造检测器。sileroModelPath 为空或文件不存在时不加载模型，只记一次警告，
    /// <see cref="SpeechDetected"/> 永不触发（空闲计时将只由模型回复事件重置）。
    /// </summary>
    public VadSpeechActivity(string? sileroModelPath, AudioOptions audio, ILogger<VadSpeechActivity>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(audio);
        _modelPath = string.IsNullOrWhiteSpace(sileroModelPath) || !File.Exists(sileroModelPath) ? null : sileroModelPath;
        _threshold = (float)audio.VadThreshold;
        _sampleRate = audio.SampleRate < 8000 ? 16000 : audio.SampleRate;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        if (_modelPath is null)
        {
            _logger.LogWarning("Silero VAD 模型缺失，助理空闲计时只由模型回复事件重置，不再检测用户语音。");
        }
    }

    /// <inheritdoc />
    public event Action? SpeechDetected;

    /// <summary>采集旁路入口（非阻塞）：无模型或空样本时丢弃；否则按 512 点窗口喂 Silero，命中即触发事件。</summary>
    public void Accept(ReadOnlySpan<float> samples, int sampleRate)
    {
        if (_modelPath is null || samples.IsEmpty || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        bool speech;
        lock (_gate)
        {
            var detector = _detector ??= SileroVoiceActivity.Create(_modelPath, _threshold, _sampleRate);
            var buffer = _pending ??= new float[WindowSize];
            speech = false;
            var offset = 0;
            while (offset < samples.Length)
            {
                var take = Math.Min(WindowSize - _pendingCount, samples.Length - offset);
                samples.Slice(offset, take).CopyTo(buffer.AsSpan(_pendingCount));
                _pendingCount += take;
                offset += take;
                if (_pendingCount == WindowSize)
                {
                    speech |= detector.Evaluate(buffer, sampleRate) > _threshold;
                    _pendingCount = 0;
                }
            }
        }

        if (speech)
        {
            RaiseSpeechDetected();
        }
    }

    /// <summary>释放检测器（幂等）。事件在采集线程触发，订阅方异常只吞不抛，不能拖垮采集链。</summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        lock (_gate)
        {
            _detector?.Dispose();
            _detector = null;
            _pending = null;
        }

        return ValueTask.CompletedTask;
    }

    private void RaiseSpeechDetected()
    {
        var handlers = SpeechDetected;
        if (handlers is null)
        {
            return;
        }

        try
        {
            handlers.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[VadSpeechActivity] 语音活动回调抛出异常，已忽略。");
        }
    }
}
