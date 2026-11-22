namespace Netor.Sayinput.Infrastructure.Platform.Shell;

/// <summary>崩溃恢复信息：下次启动检测到的崩溃标记内容。</summary>
public sealed record CrashInfo(string DumpPath, string LogDirectory);

/// <summary>
/// 崩溃恢复（07 §7）：管理崩溃标记与转储保留。
/// 崩溃时写入 <c>crash.marker</c> 记录转储路径；下次启动检测并提示一次后确认清除；
/// 转储文件 <c>crash-*.dmp</c> 保留最近 3 份，启动时清理。
/// </summary>
public sealed class CrashRecovery
{
    private const string MarkerFileName = "crash.marker";

    private readonly string _logsDirectory;

    public CrashRecovery(string logsDirectory)
    {
        _logsDirectory = Path.GetFullPath(logsDirectory);
    }

    /// <summary>日志目录完整路径（转储与标记所在目录）。</summary>
    public string LogsDirectory => _logsDirectory;

    /// <summary>崩溃标记文件完整路径。</summary>
    public string MarkerPath => Path.Combine(_logsDirectory, MarkerFileName);

    /// <summary>
    /// 写入崩溃标记，记录转储文件路径。供崩溃处理路径调用，本身不抛出。
    /// </summary>
    public bool TryWriteMarker(string dumpPath, out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(_logsDirectory);
            File.WriteAllText(MarkerPath, dumpPath);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 检测是否存在未确认的崩溃标记。存在时返回崩溃信息（转储路径 + 日志目录），
    /// 不删除标记；确认后再调用 <see cref="Acknowledge"/>。
    /// </summary>
    public bool TryDetectPendingCrash(out CrashInfo? info)
    {
        info = null;
        try
        {
            if (!File.Exists(MarkerPath))
            {
                return false;
            }

            var dumpPath = File.ReadAllText(MarkerPath).Trim();
            if (string.IsNullOrEmpty(dumpPath))
            {
                return false;
            }

            info = new CrashInfo(dumpPath, _logsDirectory);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 确认崩溃提示已展示，清除标记。之后不再重复打扰。
    /// </summary>
    public void Acknowledge()
    {
        try
        {
            if (File.Exists(MarkerPath))
            {
                File.Delete(MarkerPath);
            }
        }
        catch (IOException)
        {
            // 删除失败留待下次启动重试。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// 清理过期转储，仅保留最近 3 份（按文件名时间排序）。启动时调用。
    /// </summary>
    public void CleanupDumps()
    {
        try
        {
            if (!Directory.Exists(_logsDirectory))
            {
                return;
            }

            var dumps = Directory
                .EnumerateFiles(_logsDirectory, "crash-*.dmp")
                .OrderByDescending(f => f, StringComparer.Ordinal)
                .ToList();

            foreach (var dump in dumps.Skip(3))
            {
                try
                {
                    File.Delete(dump);
                }
                catch (IOException)
                {
                    // 被占用时跳过，下次启动再清理。
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
