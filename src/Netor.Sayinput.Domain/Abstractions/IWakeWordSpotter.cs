namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 流式唤醒词检测（04 §2.2.1）。<see cref="Accept"/> 运行在音频回调线程，只做推理与状态读取。
/// </summary>
public interface IWakeWordSpotter : IDisposable
{
    /// <summary>喂一块音频。命中返回唤醒词原文；未命中返回 null。不得抛异常。</summary>
    string? Accept(ReadOnlySpan<float> block, int sampleRate);

    /// <summary>丢弃当前累积状态。不得抛异常。</summary>
    void Reset();
}
