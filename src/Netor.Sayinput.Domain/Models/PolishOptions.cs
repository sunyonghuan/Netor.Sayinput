namespace Netor.Sayinput.Domain.Models;

/// <summary>文本整理配置，对应 07 §2.2 的 polish 对象。</summary>
public sealed record PolishOptions
{
    public bool Enabled { get; init; } = true;
    public string Mode { get; init; } = "Light";
    public double MinConfidence { get; init; } = 0.6;
    public string LoraDir { get; init; } = "polish_lora";
    public string MultiLora { get; init; } = "multi-lora.gguf";
    public string ExtractLora { get; init; } = "extract-lora.gguf";
    public string ReminderLora { get; init; } = "reminder-lora.gguf";
    public int GuardMinLength { get; init; } = 30;
    public double GuardRatio { get; init; } = 0.5;

    /// <summary>整理引擎实现方式。改动后需要重启应用才会换实现。</summary>
    public PolishEngineKind Engine { get; init; } = PolishEngineKind.Local;

    /// <summary>线上 Base URL，例如 https://api.openai.com/v1。空串表示未配置。</summary>
    public string OnlineBaseUrl { get; init; } = "";

    /// <summary>线上 API Key。明文存 config.json，与 speech.apiKey 同策略；不写日志。</summary>
    public string OnlineApiKey { get; init; } = "";

    /// <summary>线上请求体的 model 字段。</summary>
    public string OnlineModel { get; init; } = "gpt-4o-mini";

    /// <summary>单次线上请求超时秒数，钳制在 10–600。</summary>
    public int OnlineTimeoutSeconds { get; init; } = 60;
}
