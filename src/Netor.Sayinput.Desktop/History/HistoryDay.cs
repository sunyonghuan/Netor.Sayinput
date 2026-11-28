namespace Netor.Sayinput.Desktop.History;

/// <summary>同一天的历史记录。日期取自文件名 typed-YYYY-MM-DD。</summary>
public sealed class HistoryDay
{
    public required string Date { get; init; }

    public required IReadOnlyList<HistoryRecord> Records { get; init; }

    public string Title => $"{Date} · {Records.Count}";
}
