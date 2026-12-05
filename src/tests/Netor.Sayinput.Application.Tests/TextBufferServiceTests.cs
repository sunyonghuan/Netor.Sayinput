using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class TextBufferServiceTests
{
    [TestMethod]
    public void DeleteLastCharacter_RemovesOneTextElementAcrossBufferSections()
    {
        var buffer = new TextBufferService(new NoopPolishEngine(), new AppOptions());
        buffer.Add("甲🙂");
        Assert.IsTrue(buffer.DeleteLastCharacter());
        Assert.AreEqual("甲", buffer.GetFinalText());
        Assert.IsTrue(buffer.DeleteLastCharacter());
        Assert.AreEqual(string.Empty, buffer.GetFinalText());
        Assert.IsFalse(buffer.DeleteLastCharacter());
    }

    [TestMethod]
    public void Clear_RemovesAllCurrentDraftText()
    {
        var buffer = new TextBufferService(new NoopPolishEngine(), new AppOptions());
        buffer.Add("旧稿");
        buffer.Clear();
        Assert.AreEqual(string.Empty, buffer.GetFinalText());
    }

    private sealed class NoopPolishEngine : IPolishEngine
    {
        public bool IsAvailable => true;
        public Task WarmupAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct) => Task.FromResult(new PolishResult { Text = text, Mode = mode });
        public Task<string> ExtractAsync(string text, string systemPrompt, int maxTokens, CancellationToken ct) => Task.FromResult(text);
        public Task<string> ReminderChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct) => Task.FromResult(string.Empty);
    }
}
