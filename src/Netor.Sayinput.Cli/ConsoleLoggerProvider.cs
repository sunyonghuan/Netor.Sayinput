using Microsoft.Extensions.Logging;

namespace Netor.Sayinput.Cli;

/// <summary>
/// 控制台日志。控制台包不在依赖里，所以本文件只做最小实现：
/// 时间 + 级别 + 消息，一行为一条。不引第三方日志库，避免为调试命令加重发布体积。
/// </summary>
internal sealed class ConsoleLoggerProvider(bool verbose) : ILoggerProvider
{
    private readonly object _gate = new();

    public ILogger CreateLogger(string categoryName) => new ConsoleLogger(categoryName, verbose, _gate);

    public void Dispose()
    {
    }

    private sealed class ConsoleLogger(string category, bool verbose, object gate) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel != LogLevel.None && (verbose || logLevel >= LogLevel.Information);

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

            var shortCategory = category.Length <= 24 ? category : category[^24..];
            var line = $"{DateTime.Now:HH:mm:ss} [{Short(logLevel)}] {shortCategory}: {formatter(state, exception)}";
            lock (gate)
            {
                Console.Error.WriteLine(line);
                if (exception is not null)
                {
                    Console.Error.WriteLine(exception.ToString());
                }
            }
        }

        private static string Short(LogLevel level) => level switch
        {
            LogLevel.Trace => "TRC",
            LogLevel.Debug => "DBG",
            LogLevel.Information => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => "???",
        };
    }
}
