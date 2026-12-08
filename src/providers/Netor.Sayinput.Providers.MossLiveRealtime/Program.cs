namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// moss-live-realtime 供应商适配子进程入口：
/// 负责命令行分发与退出码约定，serve 已接线 RealtimeSession，
/// 其余五命令仍返回 notImplemented 占位，实际协议逻辑在后续步骤落地。
/// 启动即把 stdout 让给帧流，日志一律写 stderr（03 §9 硬性约定 1）。
/// </summary>
internal static class Program
{
    /// <summary>正常完成（含 --help）。</summary>
    private const int ExitOk = 0;

    /// <summary>用法错误：无参数或未知命令。</summary>
    private const int ExitArgument = 2;

    /// <summary>协议 / 实现层错误：通道中断或命令尚未实现（notImplemented）。</summary>
    private const int ExitProtocol = 3;

    /// <summary>尚未实现、但已登记的五条命令（serve 已单独接线）。</summary>
    private static readonly string[] NotImplementedCommands =
    [
        "models",
        "voices",
        "voice-validate",
        "test-connection",
        "test-conversation",
    ];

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
                "MossLiveRealtime provider. 命令: serve, " + string.Join(", ", NotImplementedCommands)).ConfigureAwait(false);
            return ExitOk;
        }

        if (string.Equals(args[0], "serve", StringComparison.Ordinal))
        {
            // serve 已接线真实会话：stdin 上行帧 → RealtimeSession → RealtimeFrameWriter 写 stdout。
            try
            {
                using var stdin = Console.OpenStandardInput();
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

        foreach (var command in NotImplementedCommands)
        {
            if (string.Equals(args[0], command, StringComparison.Ordinal))
            {
                // 后续步骤实现各命令的真实逻辑；当前统一写占位单行 JSON。
                // 注意 Console.Out 已被重定向到 stderr，必须经保存的原始 stdout 流写出。
                return await WriteNotImplementedAsync(stdout).ConfigureAwait(false);
            }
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

    /// <summary>向原始 stdout 写单行占位 JSON 并返回协议退出码 3。</summary>
    private static async Task<int> WriteNotImplementedAsync(Stream stdout)
    {
        // leaveOpen: true——stdout 归进程所有，写完不关闭底层流。
        await using var writer = new StreamWriter(stdout, leaveOpen: true);
        await writer.WriteLineAsync("{\"ok\":false,\"error\":\"notImplemented\"}").ConfigureAwait(false);
        await writer.FlushAsync().ConfigureAwait(false);
        return ExitProtocol;
    }
}