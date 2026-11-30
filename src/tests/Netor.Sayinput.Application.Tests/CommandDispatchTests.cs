using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class CommandDispatchTests
{
    [TestMethod]
    public void Commands_AreMatchedIndependentOfInputMode()
    {
        var options = new CommandOptions();
        Assert.AreEqual(VoiceCommand.CancelSession, CommandMatcher.Match("取消", options));
        Assert.AreEqual(VoiceCommand.Sleep, CommandMatcher.Match("休眠", options));
        Assert.AreEqual(VoiceCommand.None, CommandMatcher.Match("我想取消这个", options));
    }
}
