namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 块级语音概率接缝。只在 Infrastructure 内部替换，不进入 Domain 契约。
/// Evaluate 由切句器在队列消费方调用，不得写日志、不得做 I/O。
/// </summary>
internal interface IVoiceActivityProbability
{
    /// <summary>返回当前块的语音概率。大于阈值才算语音帧。</summary>
    float Evaluate(ReadOnlySpan<float> block, int sampleRate);
}
