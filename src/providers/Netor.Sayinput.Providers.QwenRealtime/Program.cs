namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// qwen-realtime 供应商适配子进程入口：
/// 负责命令行分发与退出码约定，serve 已接线 RealtimeSession，
/// models / voices / voice-validate 已接线 CatalogCommands 静态目录实现，
/// test-connection 已接线 ConnectionCommands 连接探测，
/// test-conversation 已接线 ConversationCommand 会话试播（执行 07 §5）。
/// 启动即把 stdout 让给帧流，日志一律写 stderr（03 §9 硬性约定 1）。
/// </summary>
internal static class Program
{
    /// <summary>正常完成（含 --help）。</summary>
    private const int ExitOk = 0;

    /// <summary>用法错误：无参数或未知命令。</summary>
    private const int ExitArgument = 2;

    /// <summary>协议 / 实现层错误：通道中断或会话协议失败。</summary>
    private const int ExitProtocol = 3;

    /// <summary>入口：分发命令并返回进程退出码。</summary>
    private static async Task<int> Main(string[] args)
    {
        // stdout 只允许二进制帧或单行 JSON。先保存原始 stdout 流，再把 Console 输出
        // 重定向到 stderr——这是「serve 模式 stdout 被日志污染」风险的唯一防线（02 §11 风险登记）。
        var stdout = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);

        // stderr 显式 UTF-8 无 BOM（契约 06 §2），避免 Windows 默认 OEM 代码页导致中文诊断乱码。
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);

        if (args.Length == 0)
        {
            await Console.Error.WriteLineAsync(
                "用法: provider serve --config <path> | provider <command> --config <path>").ConfigureAwait(false);
            return ExitArgument;
        }

        if (string.Equals(args[0], "--help", StringComparison.Ordinal)
            || string.Equals(args[0], "-h", StringComparison.Ordinal))
        {
            await Console.Error.WriteLineAsync(
                "QwenRealtime provider. 命令: serve, models, voices, voice-validate, test-connection, test-conversation").ConfigureAwait(false);
            return ExitOk;
        }

        if (string.Equals(args[0], "serve", StringComparison.Ordinal))
        {
            // serve 已接线真实会话：stdin 上行帧 → RealtimeSession → RealtimeFrameWriter 写 stdout。
            try
            {
                using var rawStdin = Console.OpenStandardInput();
                // 主程序 StandardInput 首写可能带 UTF-8 BOM，先剥掉再进读循环（否则帧头被污染，协议错误退出）。
                using var stdin = Netor.Sayinput.Infrastructure.Realtime.StdinBomStripper.Strip(rawStdin);
                await using var writer = new RealtimeFrameWriter(stdout);
                return await RealtimeSession.RunAsync(
                    stdin, writer, ReadConfigPath(args), CancellationToken.None).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                await Console.Error.WriteLineAsync("通道中断：" + ex.Message).ConfigureAwait(false);
                return ExitProtocol;
            }
        }

        // 目录类、连接探测与会话试播命令均已接线真实实现（执行 07 §3–§5）。
        // 注意 Console.Out 已被重定向到 stderr，必须经保存的原始 stdout 流写出。
        switch (args[0])
        {
            case "models":
                return await CatalogCommands.ModelsAsync(args, stdout).ConfigureAwait(false);
            case "voices":
                return await CatalogCommands.VoicesAsync(args, stdout).ConfigureAwait(false);
            case "voice-validate":
                return await CatalogCommands.VoiceValidateAsync(args, stdout).ConfigureAwait(false);
            case "test-connection":
                return await ConnectionCommands.TestConnectionAsync(args, stdout).ConfigureAwait(false);
            case "test-conversation":
                return await ConversationCommand.TestConversationAsync(args, stdout).ConfigureAwait(false);
        }

        await Console.Error.WriteLineAsync("未知命令: " + args[0]).ConfigureAwait(false);
        return ExitArgument;
    }

    /// <summary>从 <c>--config &lt;path&gt;</c> 取配置路径；缺失返回 null，由调用方处理。</summary>
    private static string? ReadConfigPath(string[] args)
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
