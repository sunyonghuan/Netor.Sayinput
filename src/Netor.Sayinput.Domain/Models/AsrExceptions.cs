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
public sealed class AsrInferenceException : Exception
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
