namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 采集旁路：PTT 期间把每一块音频同步交给流式转写（语音识别/策划/02 §4）。
/// <para>
/// 与 <see cref="IWakeWordSpotter"/> 同一性质——都在采集回调里被调用，因此**实现必须非阻塞**，
/// 只能做编码与入队，不得等待网络、不得加锁等外部资源（02 §6.2 T1）。
/// </para>
/// </summary>
public interface IStreamingAudioTap
{
    /// <summary>把一块采集音频交给当前流式会话；无活动会话时直接丢弃。</summary>
    void Accept(ReadOnlySpan<float> samples, int sampleRate);
}
