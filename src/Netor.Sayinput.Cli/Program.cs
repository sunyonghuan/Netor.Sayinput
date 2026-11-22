using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Infrastructure.Platform.Shell;

namespace Netor.Sayinput.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("Netor.Sayinput.Cli 占位宿主（T1.1 骨架，尚未接入推理）。");
            Console.WriteLine("Shell 烟雾验证命令（T1.6）：");
            Console.WriteLine("  --single-instance <安装目录> <停留秒>");
            Console.WriteLine("  --crash-test <日志目录>");
            Console.WriteLine("  --crash-check <日志目录>");
            return 0;
        }

        return args[0] switch
        {
            "--single-instance" => RunSingleInstance(args),
            "--crash-test" => RunCrashTest(args),
            "--crash-check" => RunCrashCheck(args),
            _ => 2,
        };
    }

    private static int RunSingleInstance(string[] args)
    {
        if (args.Length < 3 || !double.TryParse(args[2], out var seconds))
        {
            Console.Error.WriteLine("用法: --single-instance <安装目录> <停留秒>");
            return 2;
        }

        var install = args[1];
        var guard = new SingleInstanceLock(install);
        if (!guard.TryAcquire())
        {
            Console.WriteLine($"[{guard.MutexName}] 已有实例在运行，立即退出");
            return 0;
        }

        Console.WriteLine($"[{guard.MutexName}] 已获取单实例锁，停留 {seconds} 秒");
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        Console.WriteLine("退出");
        return 0;
    }

    private static int RunCrashTest(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("用法: --crash-test <日志目录>");
            return 2;
        }

        var logs = args[1];
        var recovery = new CrashRecovery(logs);
        var handler = new CrashHandler(NullLogger<CrashHandler>.Instance, recovery);
        handler.HandleCrash(new InvalidOperationException("CLI 崩溃测试"));

        // HandleCrash 内部会调用 Environment.Exit(1)，正常到不了这里。
        return 1;
    }

    private static int RunCrashCheck(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("用法: --crash-check <日志目录>");
            return 2;
        }

        var recovery = new CrashRecovery(args[1]);
        if (recovery.TryDetectPendingCrash(out var info) && info is not null)
        {
            Console.WriteLine($"检测到崩溃标记: {info.DumpPath}");
            recovery.Acknowledge();
            return 1;
        }

        Console.WriteLine("无待处理崩溃标记");
        return 0;
    }
}
