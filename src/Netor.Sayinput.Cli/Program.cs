using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Platform.Shell;

namespace Netor.Sayinput.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("Shell 烟雾验证命令（T1.6）：");
            Console.WriteLine("  --single-instance <安装目录> <停留秒>");
            Console.WriteLine("  --crash-test <日志目录>");
            Console.WriteLine("  --crash-check <日志目录>");
            Console.WriteLine("  --config-smoke <验证目录>");
            Console.WriteLine("无麦克风验证链路：");
            Console.WriteLine("  " + ReplayCommand.Usage);
            return 0;
        }

        return args[0] switch
        {
            "--single-instance" => RunSingleInstance(args),
            "--crash-test" => RunCrashTest(args),
            "--crash-check" => RunCrashCheck(args),
            "--config-smoke" => RunConfigSmoke(args),
            ReplayCommand.Argument => ReplayCommand.Run(args),
            _ => 2,
        };
    }

    private static int RunConfigSmoke(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("用法: --config-smoke <验证目录>");
            return 2;
        }

        var directory = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(directory);
        var configPath = Path.Combine(directory, "config.json");
        File.WriteAllText(configPath, "{\"input_mode\":\"wake\",\"futureField\":\"preserve-me\"}");

        var settings = new JsonAppSettings(
            configPath,
            [new V1ToV2ConfigMigrator()],
            NullLogger<JsonAppSettings>.Instance);
        if (settings.Current.InputMode != InputMode.VoiceWake || settings.Current.SchemaVersion != 2)
        {
            Console.Error.WriteLine("配置迁移断言失败");
            return 1;
        }

        var migrated = JsonNode.Parse(File.ReadAllText(configPath))?.AsObject();
        if (migrated?["legacy"]?["futureField"]?.GetValue<string>() != "preserve-me")
        {
            Console.Error.WriteLine("迁移后的未知字段保留断言失败");
            return 1;
        }

        settings.SaveAsync(settings.Current with { TtsEnabled = false }, CancellationToken.None)
            .GetAwaiter().GetResult();
        var reloaded = settings.Reload();
        var saved = JsonNode.Parse(File.ReadAllText(configPath))?.AsObject();
        var legacy = saved?["legacy"]?.AsObject();
        if (reloaded.TtsEnabled || legacy?["futureField"]?.GetValue<string>() != "preserve-me")
        {
            Console.Error.WriteLine("配置保存、重载或未知字段保留断言失败");
            return 1;
        }

        Console.WriteLine($"配置 smoke 通过: schemaVersion={reloaded.SchemaVersion}, inputMode={reloaded.InputMode}, unknownFieldPreserved=true");
        return 0;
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
