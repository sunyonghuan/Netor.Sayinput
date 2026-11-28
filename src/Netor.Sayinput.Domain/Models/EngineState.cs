namespace Netor.Sayinput.Domain.Models;

/// <summary>引擎健康状态（04 §1.3）。</summary>
public enum EngineState
{
    /// <summary>未加载，或加载已回滚。</summary>
    Unloaded,

    /// <summary>正在加载。</summary>
    Loading,

    /// <summary>可以接受推理。</summary>
    Ready,

    /// <summary>运行中失去连接，下次加载可以重试。</summary>
    Faulted,
}
