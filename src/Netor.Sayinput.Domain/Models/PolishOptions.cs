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
}
