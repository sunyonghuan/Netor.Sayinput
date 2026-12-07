using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Platform.Update;

/// <summary>
/// 检查并下载程序更新到用户数据 updates。不下载模型，也不把包写进 models。
/// 安装失败时隔离 pending，避免下次启动反复重试同一个坏包。
/// </summary>
public sealed class FileAppUpdater : IAppUpdater
{
    private readonly IAppSettings _settings;
    private readonly ILogger<FileAppUpdater> _logger;
    private readonly IUpdateTransport _transport;
    private readonly string _currentVersion;
    private readonly string _updatesDirectory;
    private readonly UpdatePackageApplier _applier;

    /// <summary>本安装的发行卷（local / local-nocuda / online）。空白表示不校验清单的卷名。</summary>
    private readonly string _edition;

    public FileAppUpdater(
        string installDirectory,
        string userDataDirectory,
        IAppSettings settings,
        ILogger<FileAppUpdater> logger,
        IUpdateTransport transport,
        string currentVersion,
        string edition = "")
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(transport);
        _settings = settings;
        _logger = logger;
        _transport = transport;
        _currentVersion = string.IsNullOrWhiteSpace(currentVersion) ? "0.0.0" : currentVersion;
        _updatesDirectory = Path.Combine(Path.GetFullPath(userDataDirectory), "updates");
        _applier = new UpdatePackageApplier(installDirectory, _updatesDirectory, logger);
        // edition.json 里的 edition 是「本地/线上」两分类，而包有 local / local-nocuda / online 三卷。
        // 更新只校验大类：local 与 local-nocuda 互升不会丢能力（只是运行时库多或少一个目录），
        // 跨大类才会丢。存大类值更宽容，也避免用户为了装 nocuda 卷而要重新搭环境。
        _edition = string.IsNullOrWhiteSpace(edition)
            ? new EditionProfileReader(installDirectory).Read().NormalizedEdition
            : EditionNames.Normalize(edition);
    }


    public bool HasPending => File.Exists(_applier.PendingPath);

    public string HealthPath => _applier.HealthPath;

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct)
    {
        var update = _settings.Current.Update ?? new UpdateOptions();
        if (!update.Enabled)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Disabled, null, "自动更新未开启");
        }

        if (string.IsNullOrWhiteSpace(update.FeedUrl))
        {
            return new UpdateCheckResult(UpdateCheckStatus.Unavailable, null, "未配置更新地址");
        }

        if (!IsAllowed(update.FeedUrl))
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "更新地址只允许 http、https 或本地 file");
        }

        try
        {
            var json = await _transport.GetStringAsync(update.FeedUrl, ct).ConfigureAwait(false);
            var feed = JsonSerializer.Deserialize(json, PlatformJsonContext.Default.UpdateFeed);
            if (feed is null || string.IsNullOrWhiteSpace(feed.Version) || string.IsNullOrWhiteSpace(feed.Url))
            {
                return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "更新清单不完整");
            }

            if (string.IsNullOrWhiteSpace(feed.Sha256) || !IsAllowed(feed.Url))
            {
                return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "更新清单缺少校验和或地址不被允许");
            }

            // 清单声明了卷名就要求同类：跨卷升级会静默丢掉本地推理（或白背一堆原生库）。
            var feedEdition = (feed.Edition ?? string.Empty).Trim();
            if (feedEdition.Length > 0
                && !string.Equals(EditionNames.Normalize(feedEdition), _edition, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning(
                    "更新清单是 {FeedEdition} 版，当前安装是 {Installed} 版，已跳过更新",
                    feedEdition,
                    _edition);
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, null, "更新清单与本安装的发行版不一致");
            }


            if (!UpdateVersion.IsNewer(_currentVersion, feed.Version))
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, null, "已是当前版本");
            }

            var offer = new UpdateOffer(feed.Version.Trim(), feed.Url.Trim(), feed.Bytes, feed.Sha256.Trim());
            return new UpdateCheckResult(UpdateCheckStatus.Available, offer, "发现新版本");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "检查更新失败");
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "检查更新失败");
        }
    }

    public async Task<UpdateDownloadResult> DownloadAsync(UpdateOffer offer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(offer);
        if (!IsAllowed(offer.Url) || string.IsNullOrWhiteSpace(offer.Sha256))
        {
            return new UpdateDownloadResult(false, "更新包地址或校验和无效", "");
        }

        var incoming = Path.Combine(_updatesDirectory, "incoming");
        Directory.CreateDirectory(incoming);
        var destination = Path.Combine(incoming, Safe(offer.Version) + ".pkg");
        if (!IsUnder(destination, _updatesDirectory))
        {
            return new UpdateDownloadResult(false, "下载路径越界", "");
        }

        var temporary = destination + ".download";
        try
        {
            await _transport.CopyToFileAsync(offer.Url, temporary, ct).ConfigureAwait(false);
            var info = new FileInfo(temporary);
            if (offer.Bytes > 0 && info.Length != offer.Bytes)
            {
                TryDelete(temporary);
                return new UpdateDownloadResult(false, "更新包大小不符", "");
            }

            var hash = Sha256File.Compute(temporary);
            if (!string.Equals(hash, offer.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(temporary);
                return new UpdateDownloadResult(false, "更新包校验和不匹配", "");
            }

            if (File.Exists(destination))
            {
                File.Delete(destination);
            }

            File.Move(temporary, destination);
            var pending = new PendingUpdate
            {
                Version = offer.Version,
                PackagePath = destination,
                Sha256 = hash,
                Bytes = info.Length,
            };
            AtomicFileWriter.WriteAllText(
                _applier.PendingPath,
                JsonSerializer.Serialize(pending, PlatformJsonContext.Default.PendingUpdate));
            TryDelete(Path.Combine(_updatesDirectory, "failed.json"));
            return new UpdateDownloadResult(true, "已下载并校验", destination);
        }
        catch (OperationCanceledException)
        {
            TryDelete(temporary);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "下载更新失败");
            TryDelete(temporary);
            return new UpdateDownloadResult(false, "下载更新失败", "");
        }
    }

    public UpdateApplyResult ApplyPending() => ApplyPending(null);

    public UpdateApplyResult ApplyPending(Action? afterBackup)
    {
        var result = _applier.Apply(afterBackup);
        if (!result.Succeeded)
        {
            Quarantine();
            _logger.LogWarning("更新安装失败：{Detail}", result.Detail);
        }

        return result;
    }

    public UpdateApplyResult RollbackLast() => _applier.RollbackLast();

    public void MarkHealthy() => _applier.MarkHealthy();

    private void Quarantine()
    {
        if (!File.Exists(_applier.PendingPath))
        {
            return;
        }

        var failed = Path.Combine(_updatesDirectory, "failed.json");
        try
        {
            File.Move(_applier.PendingPath, failed, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "隔离失败的更新包记录失败");
        }
    }

    private static bool IsAllowed(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeFile);
    }

    private static bool IsUnder(string path, string root)
    {
        var full = Path.GetFullPath(path);
        var baseDir = Path.GetFullPath(root);
        if (!baseDir.EndsWith(Path.DirectorySeparatorChar))
        {
            baseDir += Path.DirectorySeparatorChar;
        }

        return full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase);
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
