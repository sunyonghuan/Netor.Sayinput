using Microsoft.Extensions.Logging;

namespace Netor.Sayinput.Infrastructure.Logging;

/// <summary>文件日志提供程序。所有日志器共享同一把写锁与目录配置。</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly FileLoggerOptions _options;
    private readonly object _gate = new();

    public FileLoggerProvider(FileLoggerOptions options)
    {
        _options = options;
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName, _options, _gate);

    public void Dispose()
    {
    }
}
