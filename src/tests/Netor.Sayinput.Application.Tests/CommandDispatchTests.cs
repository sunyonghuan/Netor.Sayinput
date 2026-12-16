using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.Realtime;
using Netor.Sayinput.Application.Reminders;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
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

    [TestMethod]
    public async Task DispatchCommand_ToAssistant_AssistantUnavailable_SpeaksCueAndPostsNothing()
    {
        var channel = new PipelineChannel();
        var speech = new RecordingSpeech();
        var buffer = new RecordingBuffer();
        var executor = CreateExecutor(channel, speech, buffer, assistant: null);

        await executor.DispatchCommandAsync(VoiceCommand.ToAssistant, CancellationToken.None);

        // 不可用时只能播报：不假装进了助理，也不能把「助手模式」这句当正文写进缓冲。
        Assert.AreEqual(1, speech.Cues.Count);
        Assert.AreEqual(PipelineEffectExecutor.AssistantUnavailableCue, speech.Cues[0]);
        Assert.IsFalse(channel.Reader.TryRead(out _), "助理不可用时不应投递事件");
        Assert.AreEqual(0, buffer.Added.Count);
    }

    [TestMethod]
    public async Task DispatchCommand_ToAssistant_AssistantEnabled_PostsEventWithoutCue()
    {
        var channel = new PipelineChannel();
        var speech = new RecordingSpeech();
        var buffer = new RecordingBuffer();
        var executor = CreateExecutor(
            channel, speech, buffer, new FakeAssistantWakeHandler { IsEnabled = true });

        await executor.DispatchCommandAsync(VoiceCommand.ToAssistant, CancellationToken.None);

        Assert.IsTrue(channel.Reader.TryRead(out var posted), "助理可用时应投递事件");
        Assert.IsTrue(posted is AssistantModeRequestedEvent, "应投递 AssistantModeRequestedEvent");
        Assert.AreEqual(0, speech.Cues.Count);
        Assert.AreEqual(0, buffer.Added.Count);
    }

    private static PipelineEffectExecutor CreateExecutor(
        PipelineChannel channel,
        RecordingSpeech speech,
        RecordingBuffer buffer,
        IAssistantWakeHandler? assistant)
    {
        var machine = new AppStateMachine();
        var nag = new NagCoordinator(new FakeReminders(), channel, machine);

        // 只驱动命令分支，未触及的依赖传 null!；顺序与真实构造函数一致（nag/speech 必填）。
        return new PipelineEffectExecutor(
            new AppOptions(),
            machine,
            channel,
            null!,
            null!,
            buffer,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            nag,
            speech,
            assistant: assistant);
    }

    private sealed class FakeAssistantWakeHandler : IAssistantWakeHandler
    {
        public bool IsEnabled { get; init; }

        public bool IsActive => false;

        public Task<AssistantStartResult> TryStartAsync(CancellationToken cancellationToken) => Task.FromResult(AssistantStartResult.Started);

        public Task<bool> PreemptForPttAsync(bool allowFallback, CancellationToken cancellationToken) =>
            Task.FromResult(true);

        public Task HangUpAsync() => Task.CompletedTask;
    }

    private sealed class FakeReminders : IReminderService
    {
        public IReadOnlyList<Reminder> All => [];

        public event EventHandler<Reminder>? Due2
        {
            add { }
            remove { }
        }

        public Task AddAsync(Reminder reminder, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RemoveAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task UpdateAsync(Reminder reminder, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<ReminderTurnResult> ParseTurnAsync(
            string text,
            IReadOnlyList<ChatMessage> history,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public IReadOnlyList<Reminder> Due(DateTimeOffset now) => [];

        public Task CheckDueAsync(DateTimeOffset now, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RecordingSpeech : ISpeechService
    {
        public List<string> Cues { get; } = [];

        public bool IsEnabled { get; set; } = true;

        public void Enqueue(string text, CuePriority priority = CuePriority.Normal) => Cues.Add(text);

        public Task<PreviewResult> PreviewAsync(
            string text,
            SynthesisOptions options,
            CancellationToken cancellationToken) => Task.FromResult(PreviewResult.Silent);

        public Task SpeakAsync(string text, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task PreloadAsync(IEnumerable<string> texts, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public void CancelAll()
        {
        }
    }

    private sealed class RecordingBuffer : ITextBufferService
    {
        public List<string> Added { get; } = [];

        public void Add(string text) => Added.Add(text);

        public Task<PolishAttempt> PolishAsync(PolishMode mode, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public string GetFinalText() => string.Empty;

        public Task<FlushResult> FlushAsync(bool enterAfterwards, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public UndoResult? Undo() => null;

        public bool DeleteLastCharacter() => false;

        public void Clear()
        {
        }

        public void ReplaceAll(string text)
        {
        }

        public IDisposable BeginEdit() => throw new NotSupportedException();

        public PanelSnapshot Snapshot() => throw new NotSupportedException();
    }
}
