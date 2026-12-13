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

    [TestMethod]
    public void Match_ToAssistant_DefaultWords()
    {
        var options = new CommandOptions();

        Assert.AreEqual(VoiceCommand.ToAssistant, CommandMatcher.Match("助手模式", options));
        Assert.AreEqual(VoiceCommand.ToAssistant, CommandMatcher.Match("助理模式。", options));
    }

    [TestMethod]
    public void Match_ToAssistant_DoesNotStealOtherCommands()
    {
        var options = new CommandOptions();

        Assert.AreEqual(VoiceCommand.Send, CommandMatcher.Match("发送", options));
        Assert.AreEqual(VoiceCommand.ToDictation, CommandMatcher.Match("听写模式", options));
    }

    [TestMethod]
    public void Match_ToAssistant_EmptyWordsFallsBackToNone()
    {
        var options = new CommandOptions { ToAssistant = [] };

        Assert.AreEqual(VoiceCommand.None, CommandMatcher.Match("助手模式", options));
    }
}