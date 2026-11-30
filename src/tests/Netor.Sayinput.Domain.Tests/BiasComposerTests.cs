using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class BiasComposerTests
{
    private readonly BiasComposer _composer = new();

    [TestMethod]
    public void Compose_WithinLimits_KeepsPriorityOrder()
    {
        var actual = _composer.Compose(new BiasInput(
            ["发送"],
            ["屏幕"],
            ["静态"],
            ["历史"]));

        CollectionAssert.AreEqual(new[] { "发送", "屏幕", "静态", "历史" }, actual.ToArray());
    }

    [TestMethod]
    public void Compose_OverTotal_DropsHistoryBeforeHigherPriority()
    {
        var actual = _composer.Compose(new BiasInput(
            ["命令1", "命令2"],
            ["屏幕1", "屏幕2"],
            ["静态1", "静态2"],
            ["历史1", "历史2"],
            MaxTotal: 6));

        CollectionAssert.AreEqual(
            new[] { "命令1", "命令2", "屏幕1", "屏幕2", "静态1", "静态2" },
            actual.ToArray());
    }

    [TestMethod]
    public void Compose_ScreenOverShare_TrimsToMaxScreen()
    {
        var actual = _composer.Compose(new BiasInput(
            [],
            ["甲", "乙", "丙", "丁", "戊"],
            [],
            [],
            MaxScreen: 2));

        CollectionAssert.AreEqual(new[] { "甲", "乙" }, actual.ToArray());
    }

    [TestMethod]
    public void Compose_StaticOverShare_TrimsToMaxStatic()
    {
        var actual = _composer.Compose(new BiasInput(
            [],
            [],
            ["甲", "乙", "丙", "丁", "戊"],
            [],
            MaxStatic: 2));

        CollectionAssert.AreEqual(new[] { "甲", "乙" }, actual.ToArray());
    }

    [TestMethod]
    public void Compose_HistoryUsesRemainingRoom()
    {
        var actual = _composer.Compose(new BiasInput(
            ["命令"],
            [],
            [],
            ["史1", "史2", "史3", "史4"],
            MaxTotal: 3));

        CollectionAssert.AreEqual(new[] { "命令", "史1", "史2" }, actual.ToArray());
    }

    [TestMethod]
    public void Compose_DuplicateAcrossSources_KeepsHighestPriority()
    {
        var actual = _composer.Compose(new BiasInput(
            [" 发送 "],
            ["发送", "甲"],
            ["甲", "乙"],
            ["乙"]));

        CollectionAssert.AreEqual(new[] { "发送", "甲", "乙" }, actual.ToArray());
    }

    [TestMethod]
    public void Compose_AllEmpty_ReturnsEmpty()
    {
        var actual = _composer.Compose(new BiasInput([], [], [], []));

        Assert.AreEqual(0, actual.Count);
    }

    [TestMethod]
    public void Compose_CommandsOverTotal_KeepsEveryCommand()
    {
        var actual = _composer.Compose(new BiasInput(
            ["甲", "乙", "丙"],
            ["屏幕"],
            ["静态"],
            ["历史"],
            MaxTotal: 1));

        CollectionAssert.AreEqual(new[] { "甲", "乙", "丙" }, actual.ToArray());
    }

    [TestMethod]
    public void Defaults_MustMatchHotwordOptions()
    {
        // BiasInput 的默认值是 BiasComposer 的兼容兑底（调用方没传时生效），
        // HotwordOptions 才是配置默认值。两边一旦不一致，就会出现「配置文件写 40 个、合成器只放 15 个」。
        var options = new Netor.Sayinput.Domain.Models.HotwordOptions();
        var input = new BiasInput([], [], [], []);

        Assert.AreEqual(options.StaticMaxTerms, input.MaxStatic, "BiasInput.MaxStatic 与 HotwordOptions.StaticMaxTerms 默认值不一致。");
        Assert.AreEqual(options.ScreenMaxTerms, input.MaxScreen, "BiasInput.MaxScreen 与 HotwordOptions.ScreenMaxTerms 默认值不一致。");
        Assert.AreEqual(options.BiasMaxTerms, input.MaxTotal, "BiasInput.MaxTotal 与 HotwordOptions.BiasMaxTerms 默认值不一致。");
    }
}
