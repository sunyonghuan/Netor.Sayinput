namespace Netor.Sayinput.Domain.Models;

/// <summary>模型或子进程加载失败（ASR-C3、HOST-C4）。取消时不使用本异常。</summary>
public sealed class AsrLoadException : Exception
{
    public AsrLoadException(string message)
        : base(message)
    {
    }

    public AsrLoadException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>推理失败。不得用空文本伪装成功（ASR-C4）。</summary>
public class AsrInferenceException : Exception
{
    public AsrInferenceException(string message)
        : base(message)
    {
    }

    public AsrInferenceException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// 引擎正常跑完，但没有吐出任何文本。
/// <para>
/// 与 <see cref="AsrInferenceException"/> 分开的原因：这句「没有可识别的话」不是故障。
/// 上层原先只能按异常类型名分流，空结果被迫归入 <c>EngineError</c>，
/// 面板于是把「音频太短、没听到字」报成「转写引擎出错」。
/// 有了独立类型，归类靠类型而不是靠匹配消息文本。
/// </para>
/// </summary>
public sealed class AsrEmptyResultException : AsrInferenceException
{
    public AsrEmptyResultException(double audioSeconds)
        : base($"转写结果为空（音频 {audioSeconds:0.00} 秒）。")
    {
        AudioSeconds = audioSeconds;
    }

    /// <summary>送进模型的音频时长。排查时用来区分「短句被截」与「长句也听不出字」。</summary>
    public double AudioSeconds { get; }
}
