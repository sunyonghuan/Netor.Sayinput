namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// moss-live-realtime 供应商适配子进程入口（骨架）：
/// 负责命令行分发与退出码约定，六条命令当前均返回 notImplemented 占位，
/// 实际协议逻辑在步骤 7/8 落地。
/// 启动即把 stdout 让给帧流，日志一律写 stderr（03 §9 硬性约定 1）。
/// </summary>
internal static class Program
{
    /// <summary>正常完成（含 --help）。</summary>
    private const int ExitOk = 0;

    /// <summary>用法错误：无参数或未知命令。</summary>
    private const int ExitArgument = 2;

    /// <summary>协议 / 实现层错误：命令尚未实现（notImplemented）。</summary>
    private const int ExitProtocol = 3;

    /// <summary>尚未实现、但已登记的六条命令。</summary>
    private static readonly string[] NotImplementedCommands =
    [
        "serve",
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
                "MossLiveRealtime provider. 命令: " + string.Join(", ", NotImplementedCommands)).ConfigureAwait(false);
            return ExitOk;
        }

        foreach (var command in NotImplementedCommands)
        {
            if (string.Equals(args[0], command, StringComparison.Ordinal))
            {
                // 步骤 7/8 实现各命令的真实逻辑；当前统一写占位单行 JSON。
                // 注意 Console.Out 已被重定向到 stderr，必须经保存的原始 stdout 流写出。
                return await WriteNotImplementedAsync(stdout).ConfigureAwait(false);
            }
        }

        await Console.Error.WriteLineAsync("未知命令: " + args[0]).ConfigureAwait(false);
        return ExitArgument;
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
