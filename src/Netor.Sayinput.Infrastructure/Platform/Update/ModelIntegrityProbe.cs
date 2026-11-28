using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Platform.Update;

/// <summary>
/// 启动时核对安装目录里的模型路径、大小和可选校验和。
/// 清单不存在就跳过 SHA256。失败只返回缺失项，不下载。
/// </summary>
public sealed class ModelIntegrityProbe
{
    private readonly PathResolver _paths;
    private readonly string _manifestPath;
    private readonly string _cachePath;
    private readonly ILogger<ModelIntegrityProbe> _logger;

    public ModelIntegrityProbe(string installDirectory, string userDataDirectory, ILogger<ModelIntegrityProbe> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _paths = new PathResolver(installDirectory, userDataDirectory);
        _manifestPath = _paths.ResolveInstall(Path.Combine("models", "integrity.json"));
        _cachePath = Path.Combine(Path.GetFullPath(userDataDirectory), "model-integrity-cache.json");
        _logger = logger;
    }

    public IReadOnlyList<MissingAsset> Check(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            return CheckCore(options);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "模型自检失败");
            return [new MissingAsset("probe", "模型自检", "自检未能完成")];
        }
    }

    private IReadOnlyList<MissingAsset> CheckCore(AppOptions options)
    {
        if (!TryReadManifest(out var manifest))
        {
            return [new MissingAsset("integrity", "模型清单", "清单无法读取")];
        }

        var assets = ModelAssetCatalog.Create(options, manifest);
        var cache = ReadCache();
        var next = (cache.Entries ?? []).ToList();
        var changed = false;
        var missing = ModelIntegrityChecker.Evaluate(assets, path => Observe(path, assets, next, ref changed));
        if (changed)
        {
            TryWriteCache(next);
        }

        return missing;
    }

    private ModelAssetFact Observe(
        string path,
        IReadOnlyList<ModelAssetCheck> assets,
        List<ModelHashCacheEntry> cache,
        ref bool changed)
    {
        var asset = Find(assets, path);
        var full = _paths.ResolveInstall(path);
        if (asset.IsDirectory)
        {
            return new ModelAssetFact(Directory.Exists(full), 0, null);
        }

        if (!File.Exists(full))
        {
            return new ModelAssetFact(false, 0, null);
        }

        var info = new FileInfo(full);
        if (string.IsNullOrWhiteSpace(asset.Sha256))
        {
            return new ModelAssetFact(true, info.Length, null);
        }

        var hash = CachedHash(full, info, cache, ref changed);
        return new ModelAssetFact(true, info.Length, hash);
    }

    private string? CachedHash(string full, FileInfo info, List<ModelHashCacheEntry> cache, ref bool changed)
    {
        var ticks = info.LastWriteTimeUtc.Ticks;
        var hit = cache.FirstOrDefault(item =>
            string.Equals(item.Path, full, StringComparison.OrdinalIgnoreCase)
            && item.Length == info.Length
            && item.LastWriteUtcTicks == ticks
            && !string.IsNullOrWhiteSpace(item.Sha256));
        if (hit is not null)
        {
            return hit.Sha256;
        }

        string hash;
        try
        {
            hash = Sha256File.Compute(full);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "计算模型校验和失败：{Path}", full);
            return null;
        }

        cache.RemoveAll(item => string.Equals(item.Path, full, StringComparison.OrdinalIgnoreCase));
        cache.Add(new ModelHashCacheEntry
        {
            Path = full,
            Length = info.Length,
            LastWriteUtcTicks = ticks,
            Sha256 = hash,
        });
        changed = true;
        return hash;
    }

    private bool TryReadManifest(out ModelIntegrityManifest? manifest)
    {
        manifest = null;
        if (!File.Exists(_manifestPath))
        {
            return true;
        }

        try
        {
            var json = File.ReadAllText(_manifestPath);
            manifest = JsonSerializer.Deserialize(json, PlatformJsonContext.Default.ModelIntegrityManifest);
            return manifest is not null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "模型清单无法读取：{Path}", _manifestPath);
            return false;
        }
    }

    private ModelHashCache ReadCache()
    {
        if (!File.Exists(_cachePath))
        {
            return new ModelHashCache();
        }

        try
        {
            var json = File.ReadAllText(_cachePath);
            return JsonSerializer.Deserialize(json, PlatformJsonContext.Default.ModelHashCache) ?? new ModelHashCache();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "模型校验和缓存无效，将重算");
            return new ModelHashCache();
        }
    }

    private void TryWriteCache(List<ModelHashCacheEntry> entries)
    {
        try
        {
            var json = JsonSerializer.Serialize(new ModelHashCache { Entries = entries.ToArray() }, PlatformJsonContext.Default.ModelHashCache);
            AtomicFileWriter.WriteAllText(_cachePath, json);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "写入模型校验和缓存失败");
        }
    }

    private static ModelAssetCheck Find(IReadOnlyList<ModelAssetCheck> assets, string path)
    {
        foreach (var asset in assets)
        {
            if (string.Equals(asset.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                return asset;
            }
        }

        throw new InvalidOperationException("自检项不存在：" + path);
    }
}
