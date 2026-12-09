using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Desktop.Composition;

/// <summary>
/// 复合音频旁路：把同一份采集样本按序分发给多个 <see cref="IStreamingAudioTap"/>。
/// </summary>
/// <remarks>
/// 听写流式协调器与助理上行泵各是一个 tap，需要同时收到音频。
/// 各 tap 内部自行判断是否活跃，未绑定会话时直接丢弃样本。
/// </remarks>
internal sealed class CompositeStreamingTap : IStreamingAudioTap
{
    private readonly IStreamingAudioTap[] _taps;

    /// <summary>
    /// 初始化复合旁路。
    /// </summary>
    /// <param name="taps">按序接收音频的 tap 列表。</param>
    public CompositeStreamingTap(IReadOnlyList<IStreamingAudioTap> taps)
    {
        ArgumentNullException.ThrowIfNull(taps);
        _taps = [.. taps];
    }

    /// <summary>
    /// 把音频样本按序分发给每个 tap。
    /// </summary>
    /// <param name="samples">单声道归一化采样。</param>
    /// <param name="sampleRate">采样率（Hz）。</param>
    /// <remarks>
    /// 位于采集回调路径：单个 tap 抛错只影响它自己，不写日志、不向采集链路抛错，
    /// 其余 tap 照常接收。
    /// </remarks>
    public void Accept(ReadOnlySpan<float> samples, int sampleRate)
    {
        foreach (var tap in _taps)
        {
            try
            {
                tap.Accept(samples, sampleRate);
            }
            catch (Exception)
            {
                // 回调路径不写日志、不抛错，与 AudioCapture.TapStreaming 现有约束一致。
            }
        }
    }
}
