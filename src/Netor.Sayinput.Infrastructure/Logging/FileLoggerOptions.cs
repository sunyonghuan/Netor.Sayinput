namespace Netor.Sayinput.Infrastructure.Logging;

/// <summary>文件日志配置（07 §6）。</summary>
public sealed record FileLoggerOptions
{
    /// <summary>日志目录。</summary>
    public string LogDirectory { get; init; } = "logs";

    /// <summary>保留天数，超期自动删除（07 §6.1）。</summary>
    public int RetainDays { get; init; } = 14;

    /// <summary>单文件上限，超限滚动为 .1 / .2（07 §6.1）。</summary>
    public long MaxFileBytes { get; init; } = 50 * 1024 * 1024;

    /// <summary>是否允许记录识别正文（07 §6.4，生产默认 false）。</summary>
    public bool LogTranscripts { get; init; }
}
