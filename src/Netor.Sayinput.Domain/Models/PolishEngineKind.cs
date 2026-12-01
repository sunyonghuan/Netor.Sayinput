using System.Text.Json.Serialization;

namespace Netor.Sayinput.Domain.Models;

/// <summary>文本整理引擎实现方式：本地推理宿主或线上 OpenAI 兼容接口（04 线上整理方案）。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PolishEngineKind>))]
public enum PolishEngineKind
{
    /// <summary>本地推理宿主，默认。整理、提词、提醒解析都走本机模型。</summary>
    Local = 0,

    /// <summary>线上 OpenAI 兼容 /chat/completions。三个消费者一起切走。</summary>
    Online = 1,
}
