using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 只根据已经读到的文件事实判断模型是否可用。
/// 缺文件、大小不符、校验和不匹配都记为缺失；这里不下载、不修复。
/// </summary>
public static class ModelIntegrityChecker
{
    public static IReadOnlyList<MissingAsset> Evaluate(
        IReadOnlyList<ModelAssetCheck> assets,
        Func<string, ModelAssetFact> facts)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(facts);
        var missing = new List<MissingAsset>();
        foreach (var asset in assets)
        {
            var fact = facts(asset.Path);
            if (!fact.Exists)
            {
                missing.Add(new MissingAsset(asset.Key, asset.Label, asset.IsDirectory ? "目录不存在" : "文件不存在"));
                continue;
            }

            if (asset.IsDirectory)
            {
                continue;
            }

            if (fact.Length == 0)
            {
                missing.Add(new MissingAsset(asset.Key, asset.Label, "文件为空"));
                continue;
            }

            if (asset.ExactBytes is long exact && fact.Length != exact)
            {
                missing.Add(new MissingAsset(asset.Key, asset.Label, "大小不符"));
                continue;
            }

            if (asset.ExactBytes is null && fact.Length < asset.MinBytes)
            {
                missing.Add(new MissingAsset(asset.Key, asset.Label, "大小不符"));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(asset.Sha256)
                && !string.Equals(Normalize(fact.Sha256), Normalize(asset.Sha256), StringComparison.OrdinalIgnoreCase))
            {
                missing.Add(new MissingAsset(asset.Key, asset.Label, "校验和不匹配"));
            }
        }

        return missing;
    }

    private static string Normalize(string? value) => (value ?? "").Trim().ToLowerInvariant();
}
