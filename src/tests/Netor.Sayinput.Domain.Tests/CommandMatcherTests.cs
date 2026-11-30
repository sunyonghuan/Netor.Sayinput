using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class CommandMatcherTests
{
    [TestMethod]
    public void Match_RecognizesConfiguredAliasesAndKeepsExactSentenceSemantics()
    {
        var options = new CommandOptions { Clear = ["清空重写", "从头来"] };

        Assert.AreEqual(VoiceCommand.Clear, CommandMatcher.Match("清空重写。", options));
        Assert.AreEqual(VoiceCommand.Clear, CommandMatcher.Match("从头来", options));
        Assert.AreEqual(VoiceCommand.None, CommandMatcher.Match("请清空重写", options));
    }

    [TestMethod]
    public void Match_SeparatesBackspaceFromSentenceUndo()
    {
        var options = new CommandOptions();

        Assert.AreEqual(VoiceCommand.Backspace, CommandMatcher.Match("退格", options));
        Assert.AreEqual(VoiceCommand.Undo, CommandMatcher.Match("回退", options));
    }
}