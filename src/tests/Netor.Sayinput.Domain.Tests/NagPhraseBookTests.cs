using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class NagPhraseBookTests
{
    private static readonly CommandOptions Commands = new();

    [TestMethod]
    public void Classify_AckWordInsideSentence_Acknowledges()
    {
        Assert.AreEqual(NagUtteranceKind.Acknowledge, NagPhraseBook.Classify("我知道了。", Commands));
        Assert.AreEqual(NagUtteranceKind.Acknowledge, NagPhraseBook.Classify("好的，先这样", Commands));
    }

    [TestMethod]
    public void Classify_OrdinarySpeech_IsIgnored()
    {
        Assert.AreEqual(NagUtteranceKind.None, NagPhraseBook.Classify("该吃药了", Commands));
        Assert.AreEqual(NagUtteranceKind.None, NagPhraseBook.Classify("   ", Commands));
    }

    [TestMethod]
    public void Classify_SleepAndQuit_WinOverAckSubstring()
    {
        Assert.AreEqual(NagUtteranceKind.Sleep, NagPhraseBook.Classify("休眠。", Commands));
        Assert.AreEqual(NagUtteranceKind.Quit, NagPhraseBook.Classify("退出", Commands));
        Assert.AreEqual(NagUtteranceKind.None, NagPhraseBook.Classify("先别退出", Commands));
    }

    [TestMethod]
    public void Phrase_RotatesTemplatesAndJoinsText()
    {
        Assert.AreEqual("提醒，喝水", NagPhraseBook.Phrase("喝水", 0));
        Assert.AreEqual("该喝水了。", NagPhraseBook.Phrase(" 喝水 ", 1));
        Assert.AreEqual("提醒，有一条提醒", NagPhraseBook.Phrase("  ", 5));
    }
}
