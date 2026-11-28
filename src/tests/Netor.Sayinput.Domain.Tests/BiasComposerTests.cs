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
}
