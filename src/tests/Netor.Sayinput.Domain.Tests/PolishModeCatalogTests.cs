using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 人格清单的三处映射必须一一对应：枚举值、提示词资产、配置键。
/// 少一处就会在运行期变成「未知的整理人格」或「提示词文件缺失」。
/// </summary>
[TestClass]
public sealed class PolishModeCatalogTests
{
    private static AppOptions Options() => new()
    {
        Asr = new AsrOptions(),
        Polish = new PolishOptions { LoraDir = "polish_lora", MultiLora = "multi-lora.gguf" },
    };

    [TestMethod]
    public void PolishMode_ShouldExposeSevenPersonas()
    {
        var modes = Enum.GetValues<PolishMode>();

        CollectionAssert.AreEquivalent(
            new[] { "Light", "Deep", "Mail", "GenZ", "Tech", "Spec", "Review" },
            modes.Select(static mode => mode.ToString()).ToArray());
    }

    [TestMethod]
    public void Catalog_ShouldDeclareOnePromptAssetPerPersona()
    {
        var assets = ModelAssetCatalog.Create(Options(), manifest: null);
        var prompts = assets.Where(static item => item.Key.StartsWith("prompt-", StringComparison.Ordinal)).ToArray();

        Assert.AreEqual(Enum.GetValues<PolishMode>().Length, prompts.Length);
        foreach (var asset in prompts)
        {
            Assert.AreEqual("models/polish_lora", System.IO.Path.GetDirectoryName(asset.Path)!.Replace('\\', '/'));
            Assert.IsFalse(asset.IsDirectory);
        }
    }

    [TestMethod]
    public void Catalog_ShouldCoverEveryPersonaWithDistinctPromptFile()
    {
        var prompts = ModelAssetCatalog.Create(Options(), manifest: null)
            .Where(static item => item.Key.StartsWith("prompt-", StringComparison.Ordinal))
            .ToArray();

        var names = prompts.Select(static item => System.IO.Path.GetFileName(item.Path)).ToArray();
        CollectionAssert.AllItemsAreUnique(names, "每个人格必须有独立的提示词文件，不能共用。");
        CollectionAssert.Contains(names, "tech_prompt.txt");
        CollectionAssert.Contains(names, "spec_prompt.txt");
        CollectionAssert.Contains(names, "review_prompt.txt");
    }

    [TestMethod]
    public void Catalog_ShouldHonourCustomLoraDirectory()
    {
        var options = Options() with { Polish = new PolishOptions { LoraDir = "custom/lora" } };
        var prompts = ModelAssetCatalog.Create(options, manifest: null)
            .Where(static item => item.Key.StartsWith("prompt-", StringComparison.Ordinal))
            .ToArray();

        Assert.IsTrue(prompts.All(static item => item.Path.StartsWith("custom/lora/", StringComparison.Ordinal)));
    }
}
