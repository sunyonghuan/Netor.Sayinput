using Microsoft.Extensions.Logging;

namespace Netor.Sayinput.Infrastructure.Logging;

/// <summary>
/// 文件日志的 DI 注册扩展（07 §6）。供组合根在 AddLogging 中装配 FileLoggerProvider。
/// </summary>
public static class LoggingServiceCollectionExtensions
{
    /// <summary>按日志目录注册文件日志，其余参数取默认值（07 §6.1）。</summary>
    public static ILoggingBuilder AddSayinputFileLogger(this ILoggingBuilder builder, string logDirectory)
    {
        return builder.AddSayinputFileLogger(new FileLoggerOptions { LogDirectory = logDirectory });
    }

    /// <summary>按完整选项注册文件日志。</summary>
    public static ILoggingBuilder AddSayinputFileLogger(this ILoggingBuilder builder, FileLoggerOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        builder.AddProvider(new FileLoggerProvider(options));
        return builder;
    }
}
