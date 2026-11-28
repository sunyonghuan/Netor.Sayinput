using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class ScreenTermParserTests
{
    [TestMethod]
    public void Parse_SplitsLinesAndStripsMarkers()
    {
        var actual = ScreenTermParser.Parse("1. Kubernetes\n- 项目甲，\"Sayinput\"\n• 网关", 20);

        CollectionAssert.AreEqual(new[] { "Kubernetes", "项目甲", "Sayinput", "网关" }, actual.ToArray());
    }

    [TestMethod]
    public void Parse_DropsExplanationShortAndDuplicate()
    {
        var actual = ScreenTermParser.Parse("以下是术语\n甲\n甲\n输出结果\n，", 20);

        CollectionAssert.AreEqual(new[] { "甲" }, actual.ToArray());
    }

    [TestMethod]
    public void Parse_StopsAtMaxTerms()
    {
        var actual = ScreenTermParser.Parse("甲，乙，丙", 2);

        CollectionAssert.AreEqual(new[] { "甲", "乙" }, actual.ToArray());
    }

    [TestMethod]
    public void Parse_EmptyOrDisabled_ReturnsEmpty()
    {
        Assert.AreEqual(0, ScreenTermParser.Parse("  ", 20).Count);
        Assert.AreEqual(0, ScreenTermParser.Parse("甲", 0).Count);
    }
}
