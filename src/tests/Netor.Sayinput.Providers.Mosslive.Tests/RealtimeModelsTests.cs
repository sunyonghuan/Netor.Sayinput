using Netor.Sayinput.Providers.Mosslive;

namespace Netor.Sayinput.Providers.Mosslive.Tests;

/// <summary>
/// 实时模型判定与模型候选构建（纯逻辑，不起子进程、不连上游）。
/// 覆盖 `moss-vl-realtime-1.0` 这类模型不支持实时控制事件的真实故障。
/// </summary>
[TestClass]
public sealed class RealtimeModelsTests
{
    [TestMethod]
    [DataRow("moss-live-1.0")]
    [DataRow("moss-live-1.0-2026-11-02")]
    public void 文档给出的实时模型属于推荐模型(string model)
    {
        Assert.IsTrue(RealtimeModels.IsRecommended(model));
        Assert.IsFalse(RealtimeModels.IsKnownUnsupported(model));
        Assert.AreEqual(0, RealtimeModels.Rank(model));
    }

    [TestMethod]
    public void 实时视觉模型属于已知不兼容()
    {
        Assert.IsTrue(RealtimeModels.IsKnownUnsupported("moss-vl-realtime-1.0"));
        Assert.IsFalse(RealtimeModels.IsRecommended("moss-vl-realtime-1.0"));
        Assert.AreEqual(2, RealtimeModels.Rank("moss-vl-realtime-1.0"));
    }

    [TestMethod]
    [DataRow("moss-speech")]
    [DataRow("moss-tts-1.5-flash")]
    [DataRow("moss-live-2.0")]
    [DataRow("whatever-new-model")]
    public void 未知模型既不推荐也不排斥(string model)
    {
        // 白名单会误杀将来新增的实时模型，所以只排除实测不兼容的族。
        Assert.IsFalse(RealtimeModels.IsKnownUnsupported(model));
        Assert.IsFalse(RealtimeModels.IsRecommended(model));
        Assert.AreEqual(1, RealtimeModels.Rank(model));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void 空白模型不属于不兼容(string model) =>
        Assert.IsFalse(RealtimeModels.IsKnownUnsupported(model));

    [TestMethod]
    public void 推荐模型即使接口未返回也补到首位()
    {
        // 真实接口返回的 16 个模型里没有 moss-live-1.0，但它是实时对话稳定 ID。
        string[] ids = ["moss-speech", "moss-vl-realtime-1.0", "moss-tts-1.5-flash"];

        var choices = RealtimeModels.BuildChoices(ids);

        Assert.AreEqual(RealtimeModels.Recommended, choices[0].Value);
        Assert.AreEqual(ids.Length + 1, choices.Length);
        StringAssert.Contains(choices[0].Label, "推荐");
    }

    [TestMethod]
    public void 已知不兼容模型排在末尾并标注()
    {
        string[] ids = ["moss-vl-realtime-1.0", "moss-speech"];

        var choices = RealtimeModels.BuildChoices(ids);

        Assert.AreEqual("moss-vl-realtime-1.0", choices[^1].Value);
        StringAssert.Contains(choices[^1].Label, "不支持实时转写");
    }

    [TestMethod]
    public void 推荐模型已在接口列表时不会重复添加()
    {
        string[] ids = ["moss-speech", "moss-live-1.0"];

        var choices = RealtimeModels.BuildChoices(ids);

        Assert.AreEqual(ids.Length, choices.Length);
        Assert.AreEqual(1, choices.Count(c => c.Value == "moss-live-1.0"));
        Assert.AreEqual("moss-live-1.0", choices[0].Value);
    }

    [TestMethod]
    public void 空列表只返回推荐模型()
    {
        var choices = RealtimeModels.BuildChoices([]);

        Assert.AreEqual(1, choices.Length);
        Assert.AreEqual(RealtimeModels.Recommended, choices[0].Value);
    }

    [TestMethod]
    public void 候选值不重复()
    {
        string[] ids = ["moss-speech", "moss-speech", "moss-live-1.0"];

        var choices = RealtimeModels.BuildChoices(ids);

        // 重复项由 ParseModelIds 去重，这里保证构建不额外制造重复。
        Assert.AreEqual(ids.Length, choices.Length);
    }
}
