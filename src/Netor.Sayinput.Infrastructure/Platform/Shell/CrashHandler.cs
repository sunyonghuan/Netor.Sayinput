using Microsoft.Extensions.Logging;

namespace Netor.Sayinput.Infrastructure.Platform.Shell;

/// <summary>
/// 崩溃处理器（07 §7 / 02 §9）：挂接全局异常边界，未捕获异常时
/// 写 Critical 日志 → 写转储 → 尝试优雅退出（3 秒上限）→ 超时强制退出。
/// </summary>
public sealed class CrashHandler : IDisposable
{
    private readonly ILogger<CrashHandler> _logger;
    private readonly CrashRecovery _recovery;
    private readonly Action _gracefulShutdown;
    private readonly TimeSpan _gracefulTimeout;
    private readonly Action<int> _exit;
    private int _handling;

    public CrashHandler(
        ILogger<CrashHandler> logger,
        CrashRecovery recovery,
        Action? gracefulShutdown = null,
        TimeSpan? gracefulTimeout = null,
        Action<int>? exit = null)
    {
        _logger = logger;
        _recovery = recovery;
        _gracefulShutdown = gracefulShutdown ?? NoOp;
        _gracefulTimeout = gracefulTimeout ?? TimeSpan.FromSeconds(3);
        _exit = exit ?? ExitProcess;
    }

    /// <summary>挂接全局异常边界。幂等，可多次调用。</summary>
    public void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
    }

    /// <summary>
    /// 处理一次致命异常：写 Critical 日志 → 写转储 → 写崩溃标记 → 尝试优雅退出。
    /// 仅处理第一次调用，后续调用被忽略，避免并发重复转储与退出。
    /// </summary>
    public void HandleCrash(Exception exception)
    {
        if (Interlocked.CompareExchange(ref _handling, 1, 0) != 0)
        {
            return;
        }

        try
        {
            _logger.LogCritical(exception, "未捕获异常，准备写入崩溃转储");

            var dumpPath = GenerateDumpPath();
            if (CrashDumpWriter.TryWriteDump(dumpPath, out var writeError))
            {
                _recovery.TryWriteMarker(dumpPath, out _);
            }
            else
            {
                _logger.LogCritical("崩溃转储写入失败：{Error}", writeError);
            }

            AttemptGracefulExit();
        }
        catch (Exception ex)
        {
            // 崩溃处理路径自身不得再崩溃。
            _logger.LogCritical(ex, "崩溃处理过程发生异常");
        }
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var exception = e.ExceptionObject as Exception ?? new InvalidOperationException("未知的未捕获异常");
        HandleCrash(exception);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        // 仅记录，不退出；任务未观察异常不应终止进程。
        _logger.LogCritical(e.Exception, "观察到未处理的任务异常");
        e.SetObserved();
    }

    private string GenerateDumpPath()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var baseName = Path.Combine(_recovery.LogsDirectory, $"crash-{stamp}");
        var candidate = baseName + ".dmp";

        var index = 1;
        while (File.Exists(candidate))
        {
            index++;
            candidate = $"{baseName}-{index}.dmp";
        }

        return candidate;
    }

    private void AttemptGracefulExit()
    {
        var shutdown = new Task(_gracefulShutdown);
        shutdown.Start();

        if (!shutdown.Wait(_gracefulTimeout))
        {
            _logger.LogCritical("优雅退出超时，强制退出");
            _exit(1);
            return;
        }

        if (shutdown.Exception is not null)
        {
            _logger.LogCritical(shutdown.Exception, "优雅退出过程发生异常，强制退出");
        }

        _exit(1);
    }

    private static void NoOp()
    {
    }

    private static void ExitProcess(int code) => Environment.Exit(code);
}
