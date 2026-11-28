using Netor.Sayinput.Application.Reminders;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class ReminderSchedulerTests
{
    [TestMethod]
    public async Task Run_ChecksImmediatelyAndStopsWhenCancelled()
    {
        using var cts = new CancellationTokenSource();
        var reminders = new StopAfterFirstCheck(cts);
        var scheduler = new ReminderScheduler(reminders, interval: TimeSpan.FromMinutes(5));

        await scheduler.RunAsync(cts.Token);

        Assert.AreEqual(1, reminders.Checks);
    }

    private sealed class StopAfterFirstCheck(CancellationTokenSource cts) : IReminderService
    {
        public int Checks { get; private set; }

        public IReadOnlyList<Reminder> All => [];

        public Task AddAsync(Reminder reminder, CancellationToken ct) => Task.CompletedTask;

        public Task RemoveAsync(Guid id, CancellationToken ct) => Task.CompletedTask;

        public Task UpdateAsync(Reminder reminder, CancellationToken ct) => Task.CompletedTask;

        public Task<ReminderTurnResult> ParseTurnAsync(
            string text,
            IReadOnlyList<ChatMessage> history,
            CancellationToken ct) =>
            Task.FromResult(new ReminderTurnResult(string.Empty, []));

        public IReadOnlyList<Reminder> Due(DateTimeOffset now) => [];

        public Task CheckDueAsync(DateTimeOffset now, CancellationToken ct)
        {
            Checks++;
            cts.Cancel();
            return Task.CompletedTask;
        }

        public event EventHandler<Reminder>? Due2 { add { } remove { } }
    }
}
