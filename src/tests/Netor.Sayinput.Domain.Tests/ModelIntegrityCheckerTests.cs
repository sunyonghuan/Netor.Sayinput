using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class ModelIntegrityCheckerTests
{
    [TestMethod]
    public void Evaluate_ShouldPassWhenSizeAndHashMatch()
    {
        var asset = Asset(exact: 4, sha: "ABCDEF");
        var missing = ModelIntegrityChecker.Evaluate([asset], _ => new ModelAssetFact(true, 4, "abcdef"));

        Assert.AreEqual(0, missing.Count);
    }

    [TestMethod]
    public void Evaluate_ShouldSkipHashWhenManifestHasNone()
    {
        var asset = Asset(exact: null, sha: null);
        var missing = ModelIntegrityChecker.Evaluate([asset], _ => new ModelAssetFact(true, 8, null));

        Assert.AreEqual(0, missing.Count);
    }

    [TestMethod]
    public void Evaluate_ShouldReportMissingFileSizeAndHash()
    {
        var assets = new[]
        {
            Asset("missing", exact: null, sha: null),
            Asset("short", exact: null, sha: null, min: 10),
            Asset("hash", exact: 4, sha: "aa"),
            Asset("dir", exact: null, sha: null, directory: true),
        };
        var missing = ModelIntegrityChecker.Evaluate(assets, path => path switch
        {
            "missing" => new ModelAssetFact(false, 0, null),
            "dir" => new ModelAssetFact(false, 0, null),
            "hash" => new ModelAssetFact(true, 4, "bb"),
            _ => new ModelAssetFact(true, 2, null),
        });

        CollectionAssert.AreEqual(
            new[] { "文件不存在", "大小不符", "校验和不匹配", "目录不存在" },
            missing.Select(item => item.Hint).ToArray());
    }

    [TestMethod]
    public void Catalog_ShouldPlaceBareLoraNameUnderModels()
    {
        var options = new AppOptions
        {
            Asr = new AsrOptions(),
            Polish = new PolishOptions { LoraDir = "polish_lora", MultiLora = "multi-lora.gguf" },
        };

        var assets = ModelAssetCatalog.Create(options, manifest: null);
        var lora = assets.Single(item => item.Key == "lora");
        var multi = assets.Single(item => item.Key == "lora-multi");

        Assert.AreEqual("models/polish_lora", lora.Path);
        Assert.AreEqual("models/polish_lora/multi-lora.gguf", multi.Path);
        Assert.IsNull(multi.Sha256);
    }

    private static ModelAssetCheck Asset(
        string key = "asr",
        long? exact = 4,
        string? sha = null,
        long min = 1,
        bool directory = false) =>
        new(key, key, key, directory, min, exact, sha);
}
