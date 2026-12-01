using System.Text.Json.Serialization;

namespace Netor.Sayinput.Domain.Models;

/// <summary>ASR 引擎实现方式（04 §6）：进程内推理、供应商适配子进程或 HTTP 降级。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AsrEngineKind>))]
public enum AsrEngineKind
{
    /// <summary>进程内 GGUF 推理，默认。</summary>
    InProcess = 0,

    /// <summary>HTTP 可配置降级（保留以兼容旧配置，逐步由 <see cref="Provider"/> 取代）。</summary>
    Http = 1,

    /// <summary>经 <c>speechs/&lt;id&gt;/</c> 适配子进程接入的语音供应商（02 §9 D8、FR-ASR-13）。</summary>
    Provider = 2,
}
