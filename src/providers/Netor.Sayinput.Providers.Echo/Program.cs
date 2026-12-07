using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.Echo;

/// <summary>
/// echo 供应商：不做任何真实转写，只把音频帧计数与长度回显为文本。
/// 用途是验证 stdio 帧层（02 §10 P3、执行单 S5）：帧头无错位、无粘包、无死锁。
/// 启动即把 stdout 让给帧流，日志一律写 stderr（03 硬性约定）。
/// </summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitArgument = 2;
    private const int ExitProtocol = 3;

    private static async Task<int> Main(string[] args)
    {
        // stdout 只允许二进制帧。任何 Console.WriteLine 都被重定向到 stderr，
        // 这是「serve 模式 stdout 被日志污染」风险的唯一防线（02 §11 风险登记）。
        var frameStream = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);

        if (args.Length == 0)
        {
            await Console.Error.WriteLineAsync("用法: provider serve --config <path> | provider <command> --config <path>");
            return ExitArgument;
        }

        if (string.Equals(args[0], "serve", StringComparison.Ordinal))
        {
            return await ServeAsync(frameStream, args).ConfigureAwait(false);
        }

        if (string.Equals(args[0], "ping", StringComparison.Ordinal))
        {
            return await PingCommand.RunAsync(args).ConfigureAwait(false);
        }

        if (string.Equals(args[0], "--help", StringComparison.Ordinal) || string.Equals(args[0], "-h", StringComparison.Ordinal))
        {
            await Console.Error.WriteLineAsync("Echo provider. 命令: serve, ping").ConfigureAwait(false);
            return ExitOk;
        }

        await Console.Error.WriteLineAsync($"未知命令: {args[0]}").ConfigureAwait(false);
        return ExitArgument;
    }

    private static async Task<int> ServeAsync(Stream frameStream, string[] args)
    {
        var configPath = ReadConfigPath(args);
        await Console.Error.WriteLineAsync($"echo serve 启动，config={configPath ?? "(未提供)"}").ConfigureAwait(false);

        try
        {
            await using var session = new EchoSession(frameStream);
            await session.RunAsync().ConfigureAwait(false);
            return ExitOk;
        }
        catch (SpeechProtocolException ex)
        {
            await Console.Error.WriteLineAsync($"协议错误，终止：{ex.Message}").ConfigureAwait(false);
            return ExitProtocol;
        }
        catch (IOException ex)
        {
            await Console.Error.WriteLineAsync($"通道中断：{ex.Message}").ConfigureAwait(false);
            return ExitProtocol;
        }
    }

    /// <summary>从 <c>--config &lt;path&gt;</c> 取配置路径；缺失返回 null，由命令自行处理。</summary>
    internal static string? ReadConfigPath(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--config", StringComparison.Ordinal))
            {
                return args[i + 1];
            }
        }

        return null;
    }
}
