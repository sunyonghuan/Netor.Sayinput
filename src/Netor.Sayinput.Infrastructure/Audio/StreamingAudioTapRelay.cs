using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// <see cref="IStreamingAudioTap"/> 的惰性转发器（语音识别/策划/02 §4）。
/// <para>
/// 采集器在 Infrastructure 里注册，流式旁路在 Desktop 里注册，两侧注册顺序与构造时机都不确定。
/// 这个转发器把「找到真正的旁路」推迟到第一次使用时，既解开了注册顺序约束，
/// 也避免在没有流式能力（进程内推理）时白构造一个协调器。
/// </para>
/// <para>
/// 解析失败一律当作「没有旁路」：实时草稿是附加能力，任何情况下都不能让采集链路失败。
/// </para>
/// </summary>
public sealed class StreamingAudioTapRelay : IStreamingAudioTap
{
    private readonly Func<IStreamingAudioTap?> _resolve;
    private IStreamingAudioTap? _inner;

    public StreamingAudioTapRelay(Func<IStreamingAudioTap?> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        _resolve = resolve;
    }

    public void Accept(ReadOnlySpan<float> samples, int sampleRate)
    {
        AcceptCore(samples, sampleRate);
    }

    private void AcceptCore(ReadOnlySpan<float> samples, int sampleRate)
    {
        var tap = Volatile.Read(ref _inner) ?? Resolve();
        if (tap is null)
        {
            return;
        }

        tap.Accept(samples, sampleRate);
    }

    /// <summary>
    /// 只缓存命中结果。缓存 null 会把「此刻还没有流式能力」固化成永久结论，
    /// 引擎在会话内切换后就不会再试一次；而不命中时重解析的代价只是一次字段读取 + 一次委托调用。
    /// </summary>
    private IStreamingAudioTap? Resolve()
    {
        IStreamingAudioTap? resolved;
        try
        {
            resolved = _resolve();
        }
        catch
        {
            // 容器里没有可选依赖时会抛；这里是采集回调路径，不能把异常扩散出去。
            return null;
        }

        if (resolved is not null)
        {
            Volatile.Write(ref _inner, resolved);
        }

        return resolved;
    }
}
