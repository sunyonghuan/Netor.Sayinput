using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class HistoryTermLearnerTests
{
    [TestMethod]
    public void Extract_SplitsAndDropsShortLongAndDuplicate()
    {
        var actual = HistoryTermLearner.Extract("你好，世界。你好！\"Sayinput\"？一二三四五六七八九十一二三四五六七");

        CollectionAssert.AreEqual(new[] { "你好", "世界", "Sayinput" }, actual.ToArray());
    }

    [TestMethod]
    public void Extract_BlankOrPunctuation_ReturnsEmpty()
    {
        Assert.AreEqual(0, HistoryTermLearner.Extract("  ").Count);
        Assert.AreEqual(0, HistoryTermLearner.Extract("，。？").Count);
        Assert.AreEqual(0, HistoryTermLearner.Extract("甲").Count);
    }

    [TestMethod]
    public void Merge_PutsNewestSentenceFirstAndCaps()
    {
        var learned = new List<string> { "旧词", "丙丁" };
        var pending = new List<string> { "甲乙。丙丁", "新词" };

        var actual = HistoryTermLearner.Merge(learned, pending).ToArray();

        CollectionAssert.AreEqual(new[] { "新词", "甲乙", "丙丁", "旧词" }, actual);
    }

    [TestMethod]
    public void Merge_DropsOldestWhenOverCap()
    {
        var pending = new List<string>();
        for (var i = 0; i < HistoryTermLearner.MaxLearned + 1; i++)
        {
            pending.Add("词" + i.ToString("000"));
        }

        var actual = HistoryTermLearner.Merge(["更旧"], pending);

        Assert.AreEqual(HistoryTermLearner.MaxLearned, actual.Count);
        Assert.AreEqual("词" + HistoryTermLearner.MaxLearned.ToString("000"), actual[0]);
        Assert.IsFalse(actual.Contains("更旧"));
        Assert.IsFalse(actual.Contains("词000"));
    }
}
