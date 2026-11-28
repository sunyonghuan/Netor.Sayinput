using System.Text.Json.Serialization;

namespace Netor.Sayinput.Desktop.History;

/// <summary>一条回填历史，字段对应 07 §4.1。</summary>
public sealed record HistoryRecord
{
    [JsonPropertyName("t")]
    public string Time { get; init; } = "";

    [JsonPropertyName("text")]
    public string Text { get; init; } = "";

    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "";

    [JsonPropertyName("chars")]
    public int Chars { get; init; }

    [JsonPropertyName("conf")]
    public double? Confidence { get; init; }

    [JsonPropertyName("durMs")]
    public int DurationMs { get; init; }

    public string Clock => Time.Length >= 16 ? Time[11..16] : Time;

    public string Summary => string.IsNullOrWhiteSpace(Text) ? "（空）" : Text;

    public string Meta => $"{Mode} · {Chars} 字 · {DurationMs} ms";
}
