using System.Text;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>
/// qianwen-asr 供应商适配子进程：把主进程上送的 16 kHz PCM 转给千问实时识别接口
/// （Qwen-Audio-ASR-Message），只取回上行转写文本。
/// 启动即把 stdout 让给帧流，日志一律写 stderr（03 §9 硬性约定 1）。
/// </summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitArgument = 2;
    private const int ExitProtocol = 3;

    private static async Task<int> Main(string[] args)
    {
        // stdout 只允许二进制帧或单行 JSON。任何 Console.WriteLine 都被重定向到 stderr，
        // 这是「serve 模式 stdout 被日志污染」风险的唯一防线（02 §11 风险登记）。
        var stdout = Console.OpenStandardOutput();

        // stderr 强制 UTF-8 无 BOM：Windows 中文环境下默认 Console 输出编码是 GBK，
        // 主进程按 UTF-8 解码会把中文诊断读成乱码（实测已现）；重定向场景下改
        // Console.OutputEncoding 还可能抛异常，所以直接包装标准错误流。
        using var stderr = new StreamWriter(
            Console.OpenStandardError(),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
        };

        Console.SetError(stderr);
        Console.SetOut(stderr);

        if (args.Length == 0)
        {
            await Console.Error.WriteLineAsync(
                "用法: provider serve --config <path> | provider <command> --config <path>").ConfigureAwait(false);
            return ExitArgument;
        }

        if (string.Equals(args[0], "serve", StringComparison.Ordinal))
        {
            return await ServeAsync(stdout, args).ConfigureAwait(false);
        }

        if (string.Equals(args[0], "ping", StringComparison.Ordinal))
        {
            return await PingCommand.RunAsync(args).ConfigureAwait(false);
        }

        if (string.Equals(args[0], "models", StringComparison.Ordinal))
        {
            return await ModelsCommand.RunAsync(args).ConfigureAwait(false);
        }

        if (string.Equals(args[0], "--help", StringComparison.Ordinal)
            || string.Equals(args[0], "-h", StringComparison.Ordinal))
        {
            await Console.Error.WriteLineAsync("qianwen-asr provider. 命令: serve, ping, models").ConfigureAwait(false);
            return ExitOk;
        }

        await Console.Error.WriteLineAsync("未知命令: " + args[0]).ConfigureAwait(false);
        return ExitArgument;
    }

    private static async Task<int> ServeAsync(Stream stdout, string[] args)
    {
        var configPath = ReadConfigPath(args);
        await Console.Error.WriteLineAsync("qianwen-asr serve 启动").ConfigureAwait(false);

        try
        {
            using var stdin = Console.OpenStandardInput();
            await QianwenSession.RunAsync(stdin, stdout, configPath, CancellationToken.None).ConfigureAwait(false);
            return ExitOk;
        }
        catch (SpeechProtocolException ex)
        {
            await Console.Error.WriteLineAsync("协议错误，终止：" + ex.Message).ConfigureAwait(false);
            return ExitProtocol;
        }
        catch (IOException ex)
        {
            await Console.Error.WriteLineAsync("通道中断：" + ex.Message).ConfigureAwait(false);
            return ExitProtocol;
        }
    }

    /// <summary>从 <c>--config &lt;path&gt;</c> 取配置路径；缺失返回 null，由调用方处理。</summary>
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
