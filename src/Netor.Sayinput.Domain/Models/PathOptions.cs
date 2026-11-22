namespace Netor.Sayinput.Domain.Models;

/// <summary>用户数据路径配置，对应 07 §2.2 的 paths 对象。</summary>
public sealed record PathOptions
{
    public string RemindersFile { get; init; } = "reminders.json";
    public string HistoryDir { get; init; } = "history";
    public string AudioDir { get; init; } = "audio";
    public string LogDir { get; init; } = "logs";
}
