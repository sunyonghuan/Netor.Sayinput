using System.Text.Json;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Reminders;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class ReminderServiceTests
{
    private string _root = string.Empty;
    private string _userData = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "sayinput-reminder-" + Guid.NewGuid().ToString("N"));
        _userData = Path.Combine(_root, "userdata");
        Directory.CreateDirectory(_userData);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    public async Task Add_PersistsAndReloads()
    {
        var fireAt = new DateTimeOffset(2026, 11, 28, 15, 0, 0, TimeSpan.FromHours(8));
        var reminder = Sample(fireAt);
        var service = Create();

        await service.AddAsync(reminder, CancellationToken.None);

        var reloaded = Create();
        Assert.AreEqual(reminder.Text, reloaded.All[0].Text);
        Assert.AreEqual(fireAt, reloaded.All[0].FireAt);
        StringAssert.Contains(File.ReadAllText(LogPath), "\"action\":\"create\"");
    }

    [TestMethod]
    public async Task CorruptFile_StaysUntouchedUntilNextSave()
    {
        File.WriteAllText(StorePath, "{");
        var service = Create();

        Assert.AreEqual(0, service.All.Count);
        Assert.AreEqual("{", File.ReadAllText(StorePath));

        await service.AddAsync(Sample(DateTimeOffset.Now), CancellationToken.None);

        var file = JsonSerializer.Deserialize(File.ReadAllText(StorePath), ReminderStoreJson.Store.ReminderStoreFile);
        Assert.AreEqual(1, file!.Items.Count);
    }

    [TestMethod]
    public async Task Due_RaisesOnceUntilAcknowledged()
    {
        var fireAt = new DateTimeOffset(2026, 11, 28, 15, 0, 0, TimeSpan.FromHours(8));
        var reminder = Sample(fireAt);
        var service = Create();
        await service.AddAsync(reminder, CancellationToken.None);
        var raised = 0;
        service.Due2 += (_, item) =>
        {
            raised++;
            Assert.AreEqual(reminder.Id, item.Id);
        };

        Assert.AreEqual(0, service.Due(fireAt.AddMinutes(-1)).Count);
        await service.CheckDueAsync(fireAt, CancellationToken.None);
        await service.CheckDueAsync(fireAt.AddMinutes(1), CancellationToken.None);

        Assert.AreEqual(1, raised);
        await service.UpdateAsync(reminder with { IsAcknowledged = true }, CancellationToken.None);
        Assert.AreEqual(0, service.Due(fireAt.AddMinutes(1)).Count);
        StringAssert.Contains(File.ReadAllText(LogPath), "\"action\":\"ack\"");
        StringAssert.Contains(File.ReadAllText(LogPath), "\"action\":\"fire\"");
    }

    [TestMethod]
    public async Task Parse_CreatesOnceAndSkipsDuplicate()
    {
        var polish = new ScriptPolish
        {
            Next = """
                ```json
                {"say":"好的，三点开会","actions":[{"op":"add","text":"开会","due":"2026-11-23T15:00:00"}]}
                ```
                """,
        };
        var service = Create(polish);

        var first = await service.ParseTurnAsync("提醒我开会", [], CancellationToken.None);
        var second = await service.ParseTurnAsync("提醒我开会", [], CancellationToken.None);

        Assert.AreEqual("好的，三点开会", first.Reply);
        Assert.AreEqual(1, first.Actions.Count);
        Assert.AreEqual(0, second.Actions.Count);
        Assert.AreEqual(1, service.All.Count);
        StringAssert.Contains(polish.Calls[0][0].Content, "现有提醒");
    }

    [TestMethod]
    public async Task Parse_UnavailableOrBadOutput_DoesNotChangeStore()
    {
        var unavailable = new ScriptPolish { IsAvailable = false };
        var service = Create(unavailable);
        var result = await service.ParseTurnAsync("开会", [], CancellationToken.None);

        Assert.AreEqual(0, unavailable.Calls.Count);
        Assert.AreEqual(0, result.Actions.Count);

        var broken = new ScriptPolish { Error = new InvalidOperationException("secret 开会") };
        service = Create(broken);
        result = await service.ParseTurnAsync("开会", [], CancellationToken.None);

        Assert.AreEqual(ReminderTurnParser.FallbackReply, result.Reply);
        Assert.AreEqual(0, service.All.Count);
    }

    [TestMethod]
    public async Task RemoveMissing_DoesNotThrow()
    {
        var service = Create();
        await service.RemoveAsync(Guid.NewGuid(), CancellationToken.None);
        Assert.AreEqual(0, service.All.Count);
    }

    private ReminderService Create(ScriptPolish? polish = null) => new(
        new MemorySettings(new AppOptions()),
        new PathResolver(Path.Combine(_root, "install"), _userData),
        polish ?? new ScriptPolish());

    private string StorePath => Path.Combine(_userData, "reminders.json");

    private string LogPath => Path.Combine(_userData, "reminders_log.jsonl");

    private static Reminder Sample(DateTimeOffset fireAt) => new()
    {
        Id = Guid.NewGuid(),
        Text = "开会",
        FireAt = fireAt,
    };

    private sealed class ScriptPolish : IPolishEngine
    {
        public bool IsAvailable { get; set; } = true;

        public string Next { get; set; } = """{"say":"","actions":[]}""";

        public Exception? Error { get; set; }

         public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];

         public Task WarmupAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<string> ExtractAsync(string text, string systemPrompt, int maxTokens, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<string> ReminderChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct)
        {
            Calls.Add(messages);
            if (Error is not null)
            {
                throw Error;
            }

            return Task.FromResult(Next);
        }
    }

    private sealed class MemorySettings(AppOptions current) : IAppSettings
    {
        public AppOptions Current { get; private set; } = current;

        public Task SaveAsync(AppOptions options, CancellationToken ct)
        {
            Current = options;
            return Task.CompletedTask;
        }

        public AppOptions Reload() => Current;

        public event EventHandler<AppOptions>? Changed { add { } remove { } }
    }
}
