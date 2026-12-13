using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 设置草稿助理模式三字段（<c>assistant.enabled</c> / <c>assistant.hangUpTimeoutMs</c> / <c>assistant.allowDictationFallback</c>）
/// 的读入与写回：读入须原样取配置值，写回须经 <see cref="SettingsDraft.ClampHangUpTimeoutMs"/> 夹到 1000–60000。
/// </summary>
[TestClass]
public sealed class SettingsDraftAssistantTests
{
    // 验证点：From 把配置里的助理三字段原样读入草稿，不做改写。
    [TestMethod]
    public void From_读入助理三字段()
    {
        var options = new AppOptions
        {
            Assistant = new AssistantOptions { Enabled = true, HangUpTimeoutMs = 12345, AllowDictationFallback = false },
        };

        var draft = SettingsDraft.From(options);

        Assert.IsTrue(draft.AssistantEnabled);
        Assert.AreEqual(12345, draft.AssistantHangUpTimeoutMs);
        Assert.IsFalse(draft.AssistantAllowDictationFallback);
    }

    // 验证点：旧配置没有 assistant 节时，From 取默认值 false / 6000 / true。
    [TestMethod]
    public void From_旧配置取默认()
    {
        var draft = SettingsDraft.From(new AppOptions());

        Assert.IsFalse(draft.AssistantEnabled);
        Assert.AreEqual(6000, draft.AssistantHangUpTimeoutMs);
        Assert.IsTrue(draft.AssistantAllowDictationFallback);
    }

    // 验证点：ToOptions 把草稿里的助理三字段写回 next.Assistant。
    [TestMethod]
    public void ToOptions_写回助理三字段()
    {
        var draft = new SettingsDraft
        {
            AssistantEnabled = true,
            AssistantHangUpTimeoutMs = 7777,
            AssistantAllowDictationFallback = false,
        };

        var next = draft.ToOptions(new AppOptions());

        Assert.IsTrue(next.Assistant.Enabled);
        Assert.AreEqual(7777, next.Assistant.HangUpTimeoutMs);
        Assert.IsFalse(next.Assistant.AllowDictationFallback);
    }

    // 验证点：草稿超时小于下限时，ToOptions 写回被夹到 1000。
    [TestMethod]
    public void ToOptions_超时过小被夹到下限()
    {
        var draft = new SettingsDraft { AssistantHangUpTimeoutMs = 10 };

        var next = draft.ToOptions(new AppOptions());

        Assert.AreEqual(1000, next.Assistant.HangUpTimeoutMs);
    }

    // 验证点：草稿超时大于上限时，ToOptions 写回被夹到 60000。
    [TestMethod]
    public void ToOptions_超时过大被夹到上限()
    {
        var draft = new SettingsDraft { AssistantHangUpTimeoutMs = 999999 };

        var next = draft.ToOptions(new AppOptions());

        Assert.AreEqual(60000, next.Assistant.HangUpTimeoutMs);
    }

    // 验证点：ClampHangUpTimeoutMs 在上下限及两侧各一格的取值：999→1000、1000→1000、60000→60000、60001→60000。
    [TestMethod]
    public void ClampHangUpTimeoutMs_边界值()
    {
        Assert.AreEqual(1000, SettingsDraft.ClampHangUpTimeoutMs(999));
        Assert.AreEqual(1000, SettingsDraft.ClampHangUpTimeoutMs(1000));
        Assert.AreEqual(60000, SettingsDraft.ClampHangUpTimeoutMs(60000));
        Assert.AreEqual(60000, SettingsDraft.ClampHangUpTimeoutMs(60001));
    }

    // 验证点：配置里 assistant.enabled 为 true 时，From 把工作模式读成 1（语音助理）。
    [TestMethod]
    public void From_AssistantEnabled_SelectsAssistantWorkMode()
    {
        var options = new AppOptions { Assistant = new AssistantOptions { Enabled = true } };

        var draft = SettingsDraft.From(options);

        Assert.AreEqual(1, draft.WorkModeIndex);
        Assert.IsTrue(draft.IsAssistantMode);
        Assert.IsFalse(draft.IsDictationMode);
    }

    // 验证点：写工作模式会反向同步 assistant.enabled，1→true、0→false。
    [TestMethod]
    public void WorkModeIndex_WritesAssistantEnabled()
    {
        var draft = SettingsDraft.From(new AppOptions());

        draft.WorkModeIndex = 1;
        Assert.IsTrue(draft.AssistantEnabled);
        Assert.IsTrue(draft.ToOptions(new AppOptions()).Assistant.Enabled);

        draft.WorkModeIndex = 0;
        Assert.IsFalse(draft.AssistantEnabled);
        Assert.IsFalse(draft.ToOptions(new AppOptions()).Assistant.Enabled);
    }

    // 验证点：进入助理命令词在 From 与 ToOptions 之间往返一致。
    [TestMethod]
    public void ToAssistantWords_RoundTrips()
    {
        var options = new AppOptions
        {
            Commands = new CommandOptions { ToAssistant = ["助手模式", "进助手"] },
        };

        var draft = SettingsDraft.From(options);
        Assert.AreEqual("助手模式, 进助手", draft.ToAssistantWordsText);

        draft.ToAssistantWordsText = "助手模式, 助理模式";
        var next = draft.ToOptions(new AppOptions());

        CollectionAssert.AreEqual(new[] { "助手模式", "助理模式" }, next.Commands.ToAssistant.ToArray());
    }

    // 验证点：命令词留空时 ToOptions 回落到基线默认值，不会写回空列表。
    [TestMethod]
    public void ToAssistantWords_EmptyFallsBackToBaseline()
    {
        var baseline = new AppOptions();
        var draft = new SettingsDraft { ToAssistantWordsText = "   " };

        var next = draft.ToOptions(baseline);

        CollectionAssert.AreEqual(baseline.Commands.ToAssistant.ToArray(), next.Commands.ToAssistant.ToArray());
    }
}
