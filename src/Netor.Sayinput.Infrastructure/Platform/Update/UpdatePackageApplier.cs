using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Platform.Update;

/// <summary>
/// 把已校验的更新包覆盖到安装目录。跳过 data、models 和 updates。
/// 覆盖前备份，任何失败都把备份拷回去，并删掉这次新建的文件。
/// </summary>
public sealed class UpdatePackageApplier
{
    private readonly string _installDirectory;
    private readonly string _updatesDirectory;
    private readonly ILogger _logger;

    public UpdatePackageApplier(string installDirectory, string updatesDirectory, ILogger logger)
    {
        _installDirectory = Path.GetFullPath(installDirectory);
        _updatesDirectory = Path.GetFullPath(updatesDirectory);
        _logger = logger;
    }

    public string PendingPath => Path.Combine(_updatesDirectory, "pending.json");

    public string AppliedPath => Path.Combine(_updatesDirectory, "applied.json");

    public string HealthPath => Path.Combine(_updatesDirectory, "health.ok");

    public UpdateApplyResult Apply(Action? afterBackup)
    {
        TryDelete(HealthPath);
        if (!TryReadPending(out var pending))
        {
            return new UpdateApplyResult(false, false, "没有待安装更新");
        }

        if (!File.Exists(pending.PackagePath))
        {
            return new UpdateApplyResult(false, false, "更新包不存在");
        }

        string hash;
        try
        {
            hash = Sha256File.Compute(pending.PackagePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读取更新包失败");
            return new UpdateApplyResult(false, false, "更新包无法读取");
        }

        if (!string.Equals(hash, pending.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateApplyResult(false, false, "更新包校验和不匹配");
        }

        var backupRoot = Path.Combine(_updatesDirectory, "backup", Safe(pending.Version));
        var backedUp = new List<string>();
        var created = new List<string>();
        try
        {
            using var zip = ZipFile.OpenRead(pending.PackagePath);
            var entries = zip.Entries
                .Where(entry => !string.IsNullOrEmpty(entry.Name) && UpdatePackageRules.IsSafeEntry(entry.FullName))
                .ToList();
            if (entries.Count == 0)
            {
                return new UpdateApplyResult(false, false, "更新包没有可安装的文件");
            }

            Directory.CreateDirectory(backupRoot);
            Backup(entries, backupRoot, backedUp);
            afterBackup?.Invoke();
            foreach (var entry in entries)
            {
                var relative = UpdatePackageRules.Normalize(entry.FullName);
                var destination = Destination(relative);
                var existed = File.Exists(destination);
                var parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                entry.ExtractToFile(destination, overwrite: true);
                if (!existed)
                {
                    created.Add(relative);
                }
            }

            var applied = new AppliedUpdate
            {
                Version = pending.Version,
                BackupDirectory = backupRoot,
                Created = created.ToArray(),
            };
            AtomicFileWriter.WriteAllText(
                AppliedPath,
                JsonSerializer.Serialize(applied, PlatformJsonContext.Default.AppliedUpdate));
            TryDelete(PendingPath);
            return new UpdateApplyResult(true, false, "已安装 " + pending.Version);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "安装更新失败，开始回滚");
            Restore(backupRoot, backedUp, created);
            TryDelete(AppliedPath);
            return new UpdateApplyResult(false, true, "安装失败，已回滚");
        }
    }

    public UpdateApplyResult RollbackLast()
    {
        if (!File.Exists(AppliedPath))
        {
            return new UpdateApplyResult(true, false, "没有需要回滚的安装");
        }

        AppliedUpdate? applied;
        try
        {
            applied = JsonSerializer.Deserialize(File.ReadAllText(AppliedPath), PlatformJsonContext.Default.AppliedUpdate);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "无法读取已安装更新");
            return new UpdateApplyResult(false, false, "无法读取已安装更新");
        }

        if (applied is null || string.IsNullOrWhiteSpace(applied.BackupDirectory))
        {
            return new UpdateApplyResult(false, false, "找不到备份");
        }

        var backedUp = Directory.Exists(applied.BackupDirectory)
            ? Directory.EnumerateFiles(applied.BackupDirectory, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(applied.BackupDirectory, file))
                .ToList()
            : [];
        Restore(applied.BackupDirectory, backedUp, applied.Created ?? []);
        TryDelete(AppliedPath);
        TryDelete(HealthPath);
        return new UpdateApplyResult(true, true, "已回滚");
    }

    public void MarkHealthy()
    {
        if (!File.Exists(AppliedPath))
        {
            return;
        }

        try
        {
            var applied = JsonSerializer.Deserialize(File.ReadAllText(AppliedPath), PlatformJsonContext.Default.AppliedUpdate);
            AtomicFileWriter.WriteAllText(HealthPath, applied?.Version ?? "ok");
            if (!string.IsNullOrWhiteSpace(applied?.BackupDirectory) && Directory.Exists(applied.BackupDirectory))
            {
                Directory.Delete(applied.BackupDirectory, recursive: true);
            }

            TryDelete(AppliedPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "记录更新健康状态失败");
        }
    }

    private bool TryReadPending(out PendingUpdate pending)
    {
        pending = new PendingUpdate();
        if (!File.Exists(PendingPath))
        {
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize(File.ReadAllText(PendingPath), PlatformJsonContext.Default.PendingUpdate);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.PackagePath) || string.IsNullOrWhiteSpace(parsed.Sha256))
            {
                return false;
            }

            pending = parsed;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "无法读取待安装更新");
            return false;
        }
    }

    private void Backup(IReadOnlyList<ZipArchiveEntry> entries, string backupRoot, List<string> backedUp)
    {
        foreach (var entry in entries)
        {
            var relative = UpdatePackageRules.Normalize(entry.FullName);
            var destination = Destination(relative);
            if (!File.Exists(destination))
            {
                continue;
            }

            var backup = Path.Combine(backupRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(backup);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(destination, backup, overwrite: true);
            backedUp.Add(relative);
        }
    }

    private void Restore(string backupRoot, IReadOnlyList<string> backedUp, IReadOnlyList<string> created)
    {
        foreach (var createdPath in created.Where(UpdatePackageRules.IsSafeEntry))
        {
            TryDelete(Destination(UpdatePackageRules.Normalize(createdPath)));
        }

        foreach (var backed in backedUp.Where(UpdatePackageRules.IsSafeEntry))
        {
            var relative = UpdatePackageRules.Normalize(backed);
            var backup = Path.Combine(backupRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(backup))
            {
                continue;
            }

            var destination = Destination(relative);
            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(backup, destination, overwrite: true);
        }
    }

    private string Destination(string relative)
    {
        var destination = Path.GetFullPath(Path.Combine(
            _installDirectory,
            relative.Replace('/', Path.DirectorySeparatorChar)));
        var root = _installDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? _installDirectory
            : _installDirectory + Path.DirectorySeparatorChar;
        if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("更新包路径越界");
        }

        return destination;
    }

    private static string Safe(string version)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = version.Select(ch => Array.IndexOf(invalid, ch) >= 0 ? '_' : ch).ToArray();
        var name = new string(chars).Trim();
        return name.Length == 0 ? "package" : name;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
    }
}
