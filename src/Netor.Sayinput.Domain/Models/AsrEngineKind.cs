using System.Text.Json.Serialization;

namespace Netor.Sayinput.Domain.Models;

/// <summary>ASR 引擎实现方式：进程内推理或 HTTP 降级（04 §6）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AsrEngineKind>))]
public enum AsrEngineKind
{
    /// <summary>进程内 GGUF 推理，默认。</summary>
    InProcess = 0,

    /// <summary>HTTP 可配置降级。</summary>
    Http = 1,
}
