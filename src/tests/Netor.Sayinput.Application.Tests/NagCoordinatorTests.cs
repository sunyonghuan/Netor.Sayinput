using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.Reminders;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class NagCoordinatorTests
{
    [TestMethod]
    public async Task Due_RepeatsThenFinishesWithoutAck()
    {
        var announcer = new RecordingAnnouncer();
        var reminders = new FakeReminders();
        var channel = new PipelineChannel();
        var seen = new List<PipelineEvent>();
        using var nag = Start(reminders, channel, announcer, maxRepeats: 2);

        reminders.Raise(Sample("喝水"));
        await WaitUntil(() =>
        {
            Drain(channel, seen);
            return announcer.Count >= 2 && seen.Exists(item => item is NagFinishedEvent);
        });

        var phrases = announcer.Snapshot();
        Assert.HasCount(2, phrases);
        Assert.IsTrue(phrases[0].Contains("喝水", StringComparison.Ordinal));
        Assert.IsFalse(reminders.Updated[0].IsAcknowledged);
        Assert.AreEqual(2, reminders.Updated[0].NagCount);
        Assert.IsInstanceOfType<NagStartedEvent>(seen[0]);
        Assert.IsInstanceOfType<NagFinishedEvent>(seen[^1]);
        Assert.IsFalse(nag.Coordinator.IsNagging);
    }

    [TestMethod]
    public async Task SecondDue_MergesIntoTheSameLoop()
    {
        var announcer = new RecordingAnnouncer();
        var reminders = new FakeReminders();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nag = new NagCoordinator(
            reminders,
            new PipelineChannel(),
            Sleeping(),
            announcer,
            (_, token) => hold.Task.WaitAsync(token),
            maxRepeats: 3);

        reminders.Raise(Sample("喝水"));
        await WaitUntil(() => announcer.Count == 1);
        reminders.Raise(Sample("吃药", "00000000-0000-0000-0000-000000000002"));
        hold.TrySetResult();
        await WaitUntil(() => announcer.Count >= 2);
        var phrases = announcer.Snapshot();

        Assert.IsTrue(phrases[1].Contains("喝水", StringComparison.Ordinal), phrases[1]);
        Assert.IsTrue(phrases[1].Contains("吃药", StringComparison.Ordinal), phrases[1]);
        nag.StopWithoutAck(postFinished: false);
    }

    [TestMethod]
    public async Task Acknowledge_StopsAndMarksReminders()
    {
        var announcer = new RecordingAnnouncer();
        var reminders = new FakeReminders();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var channel = new PipelineChannel();
        var nag = new NagCoordinator(
            reminders,
            channel,
            Sleeping(),
            announcer,
            (_, token) => hold.Task.WaitAsync(token),
            maxRepeats: 5);

        reminders.Raise(Sample("喝水"));
        await WaitUntil(() => announcer.Count == 1);
        await nag.AcknowledgeAsync(CancellationToken.None);
        hold.TrySetResult();
        await Task.Delay(50);

        Assert.HasCount(1, announcer.Snapshot());
        Assert.IsTrue(reminders.Updated.Any(item => item.IsAcknowledged));
        var seen = new List<PipelineEvent>();
        Drain(channel, seen);
        Assert.IsFalse(seen.Exists(item => item is NagFinishedEvent));
        Assert.IsFalse(nag.IsNagging);
    }

    private static Harness Start(
        FakeReminders reminders,
        PipelineChannel channel,
        RecordingAnnouncer announcer,
        int maxRepeats) =>
        new(new NagCoordinator(
            reminders,
            channel,
            Sleeping(),
            announcer,
            (_, _) => Task.CompletedTask,
            maxRepeats));

    private static AppStateMachine Sleeping()
    {
        var machine = new AppStateMachine();
        machine.Transition(new RuntimeCheckPassedEvent());
        return machine;
    }

    private static Reminder Sample(string text, string id = "00000000-0000-0000-0000-000000000001") => new()
    {
        Id = Guid.Parse(id),
        Text = text,
        FireAt = DateTimeOffset.UnixEpoch,
        NagIntervalSeconds = 8,
    };

    private static async Task WaitUntil(Func<bool> ready)
    {
        for (var i = 0; i < 100 && !ready(); i++)
        {
            await Task.Delay(20);
        }

        Assert.IsTrue(ready());
    }

    private static void Drain(PipelineChannel channel, List<PipelineEvent> seen)
    {
        while (channel.Reader.TryRead(out var item))
        {
            seen.Add(item);
        }
    }

    private sealed class Harness(NagCoordinator coordinator) : IDisposable
    {
        public NagCoordinator Coordinator { get; } = coordinator;

        public void Dispose() => Coordinator.StopWithoutAck(postFinished: false);
    }

    private sealed class RecordingAnnouncer : INagAnnouncer
    {
        private readonly object _gate = new();
        private readonly List<string> _phrases = [];

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _phrases.Count;
                }
            }
        }

        public string[] Snapshot()
        {
            lock (_gate)
            {
                return _phrases.ToArray();
            }
        }

        public void Announce(string phrase)
        {
            lock (_gate)
            {
                _phrases.Add(phrase);
            }
        }
    }

    private sealed class FakeReminders : IReminderService
    {
        private readonly object _gate = new();

        public List<Reminder> Updated { get; } = [];

        public IReadOnlyList<Reminder> All => [];

        public event EventHandler<Reminder>? Due2;

        public void Raise(Reminder reminder) => Due2?.Invoke(this, reminder);

        public Task AddAsync(Reminder reminder, CancellationToken ct) => Task.CompletedTask;

        public Task RemoveAsync(Guid id, CancellationToken ct) => Task.CompletedTask;

        public Task UpdateAsync(Reminder reminder, CancellationToken ct)
        {
            lock (_gate)
            {
                Updated.Add(reminder);
            }

            return Task.CompletedTask;
        }

        public Task<ReminderTurnResult> ParseTurnAsync(
            string text,
            IReadOnlyList<ChatMessage> history,
            CancellationToken ct) =>
            Task.FromResult(new ReminderTurnResult(string.Empty, []));

        public IReadOnlyList<Reminder> Due(DateTimeOffset now) => [];

        public Task CheckDueAsync(DateTimeOffset now, CancellationToken ct) => Task.CompletedTask;
    }
}
