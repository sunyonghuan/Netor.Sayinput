using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class ReminderTurnParserTests
{
    private static readonly Reminder Existing = new()
    {
        Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Text = "开会",
        FireAt = new DateTimeOffset(2026, 11, 23, 15, 0, 0, TimeSpan.FromHours(8)),
        IsAcknowledged = true,
        NagIntervalSeconds = 60,
    };

    [TestMethod]
    public void Parse_FencedAdd_ReadsLocalDue()
    {
        var raw = """
            好的
            ```json
            {"say":"明天下午三点提醒你开会","actions":[{"op":"add","text":"开会","due":"2026-11-23T15:00:00"}]}
            ```
            """;

        var parsed = Parse(raw);

        Assert.AreEqual("明天下午三点提醒你开会", parsed.Reply);
        var created = (CreateReminderAction)parsed.Actions[0];
        Assert.AreEqual("开会", created.Reminder.Text);
        Assert.AreEqual(new DateTime(2026, 11, 23, 15, 0, 0), created.Reminder.FireAt.ToLocalTime().DateTime);
        Assert.IsFalse(created.Reminder.IsAcknowledged);
    }

    [TestMethod]
    public void Parse_UpdateAndDeleteAndList()
    {
        var raw = """
            {"say":"已改","actions":[
              {"op":"update","id":"11111111-1111-1111-1111-111111111111","due":"2026-11-24T09:00:00"},
              {"op":"delete","id":"11111111-1111-1111-1111-111111111111"},
              {"op":"list"}
            ]}
            """;

        var parsed = Parse(raw);

        var updated = (UpdateReminderAction)parsed.Actions[0];
        Assert.AreEqual("开会", updated.Reminder.Text);
        Assert.IsFalse(updated.Reminder.IsAcknowledged);
        Assert.IsInstanceOfType(parsed.Actions[1], typeof(DeleteReminderAction));
        Assert.IsInstanceOfType(parsed.Actions[2], typeof(ListReminderAction));
    }

    [TestMethod]
    public void Parse_UnknownIdAndIntegerId_AreSkipped()
    {
        var raw = """
            {"say":"没找到","actions":[
              {"op":"delete","id":"22222222-2222-2222-2222-222222222222"},
              {"op":"delete","id":3},
              {"op":"update","id":"11111111-1111-1111-1111-111111111111","text":"开会"}
            ]}
            """;

        var parsed = Parse(raw);

        Assert.AreEqual(0, parsed.Actions.Count);
        Assert.AreEqual("没找到", parsed.Reply);
    }

    [TestMethod]
    public void Parse_NotJson_UsesFallback()
    {
        var ok = ReminderTurnParser.TryParse("我不是 JSON", [], out var parsed);

        Assert.IsFalse(ok);
        Assert.AreEqual(ReminderTurnParser.FallbackReply, parsed.Reply);
        Assert.AreEqual(0, parsed.Actions.Count);
    }

    [TestMethod]
    public void Prompt_ListsUnacknowledgedId()
    {
        var prompt = ReminderPrompt.Build(
            new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.FromHours(8)),
            [Existing, Existing with { IsAcknowledged = false, Text = "甲\"乙" }]);

        StringAssert.Contains(prompt, "现有提醒");
        StringAssert.Contains(prompt, Existing.Id.ToString("D"));
        StringAssert.Contains(prompt, "甲\\\"乙");
        Assert.AreEqual(1, CountOf(prompt, "\"id\""));
    }

    private static ReminderTurnResult Parse(string raw)
    {
        Assert.IsTrue(ReminderTurnParser.TryParse(raw, [Existing], out var parsed));
        return parsed;
    }

    private static int CountOf(string text, string token)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += token.Length;
        }

        return count;
    }
}
