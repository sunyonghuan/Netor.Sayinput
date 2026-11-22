using System.Text;
using Microsoft.Extensions.Logging;

namespace Netor.Sayinput.Infrastructure.Logging;

/// <summary>
/// 文件日志器（07 §6）：行格式 HH:mm:ss.fff [LLLL] [Module] message，
/// 按天切分、50MB 滚动、超期清理、正文隐私过滤。
/// </summary>
public sealed class FileLogger : ILogger
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _categoryName;
    private readonly FileLoggerOptions _options;
    private readonly object _gate;

    public FileLogger(string categoryName, FileLoggerOptions options, object gate)
    {
        _categoryName = categoryName;
        _options = options;
        _gate = gate;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        // 隐私规则（07 §6.4）：正文仅在 LogTranscripts=true 且级别 ≤ Debug 时记录。
        if (ContainsTranscript(state) && (!_options.LogTranscripts || logLevel > LogLevel.Debug))
        {
            return;
        }

        var message = formatter(state, exception);
        var line = FormatLine(logLevel, _categoryName, message, exception);

        lock (_gate)
        {
            AppendLine(line);
        }
    }

    private static bool ContainsTranscript<TState>(TState state)
    {
        if (state is not IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            return false;
        }

        foreach (var pair in pairs)
        {
            if (string.Equals(pair.Key, "transcript", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string FormatLine(LogLevel level, string category, string message, Exception? exception)
    {
        var sb = new StringBuilder(128);
        sb.Append(DateTime.Now.ToString("HH:mm:ss.fff"));
        sb.Append(" [").Append(LevelText(level).PadRight(5)).Append("] ");
        sb.Append('[').Append(category).Append("] ");
        sb.Append(message);

        if (exception is not null)
        {
            sb.Append(" exception=").Append(exception);
        }

        return sb.ToString();
    }

    private static string LevelText(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "CRIT",
        _ => "NONE",
    };

    private void AppendLine(string line)
    {
        Directory.CreateDirectory(_options.LogDirectory);
        CleanupIfNeeded();

        var path = GetTodayPath();
        var fileInfo = new FileInfo(path);
        if (fileInfo.Exists && fileInfo.Length >= _options.MaxFileBytes)
        {
            Rotate(path);
        }

        File.AppendAllText(path, line + Environment.NewLine, Utf8NoBom);
    }

    private string GetTodayPath() => Path.Combine(_options.LogDirectory, $"app-{DateTime.Now:yyyy-MM-dd}.log");

    private void Rotate(string currentPath)
    {
        var first = currentPath[..^".log".Length] + ".1.log";
        var second = currentPath[..^".log".Length] + ".2.log";

        if (File.Exists(second))
        {
            File.Delete(second);
        }

        if (File.Exists(first))
        {
            File.Move(first, second);
        }

        File.Move(currentPath, first);
    }

    private void CleanupIfNeeded()
    {
        var cutoff = DateTime.Now.Date.AddDays(-_options.RetainDays);

        foreach (var file in Directory.EnumerateFiles(_options.LogDirectory, "app-*.log"))
        {
            if (TryGetDate(file, out var date) && date < cutoff)
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                    // 文件被占用时跳过，下次启动再清理。
                }
            }
        }
    }

    private static bool TryGetDate(string path, out DateTime date)
    {
        date = default;

        // app-YYYY-MM-DD.log 或 app-YYYY-MM-DD.N.log
        var name = Path.GetFileName(path);
        var span = name.AsSpan();
        if (!span.StartsWith("app-", StringComparison.Ordinal) || !span.EndsWith(".log", StringComparison.Ordinal))
        {
            return false;
        }

        span = span["app-".Length..^".log".Length];
        var dotIndex = span.IndexOf('.');
        if (dotIndex >= 0)
        {
            span = span[..dotIndex];
        }

        return DateTime.TryParseExact(
            span.ToString(),
            "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out date);
    }

    private sealed class NullScope : IDisposable
    {
        public static NullScope Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}
