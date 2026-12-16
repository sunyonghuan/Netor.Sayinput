using System.Text.Json;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>设置页「空闲自动挂断（秒）」草稿：<c>assistant.idleHangUpSeconds</c> 的读入、写回与 5–600 夹取。</summary>
[TestClass]
public sealed class SettingsDraftIdleHangUpTests
{
    // 验证点：旧配置没有 idleHangUpSeconds 键时，草稿与配置均取默认 30。
    [TestMethod]
    public void From_旧配置_空闲秒数取默认30()
    {
        var draft = SettingsDraft.From(new AppOptions());

        Assert.AreEqual(30, draft.AssistantIdleHangUpSeconds);
        Assert.AreEqual(30, new AppOptions().Assistant.IdleHangUpSeconds);
    }

    // 验证点：草稿写回时超出 5–600 的值被夹住。
    public void ToOptions_空闲秒数夹在5到600()
    {
        Assert.AreEqual(5, new SettingsDraft { AssistantIdleHangUpSeconds = 1 }.ToOptions(new AppOptions()).Assistant.IdleHangUpSeconds);
        Assert.AreEqual(5, new SettingsDraft { AssistantIdleHangUpSeconds = 5 }.ToOptions(new AppOptions()).Assistant.IdleHangUpSeconds);
        Assert.AreEqual(45, new SettingsDraft { AssistantIdleHangUpSeconds = 45 }.ToOptions(new AppOptions()).Assistant.IdleHangUpSeconds);
        Assert.AreEqual(600, new SettingsDraft { AssistantIdleHangUpSeconds = 600 }.ToOptions(new AppOptions()).Assistant.IdleHangUpSeconds);
        Assert.AreEqual(600, new SettingsDraft { AssistantIdleHangUpSeconds = 9999 }.ToOptions(new AppOptions()).Assistant.IdleHangUpSeconds);
    }

    // 验证点：草稿经 JSON 序列化往返后，空闲秒数与其他助理字段保持一致。
    [TestMethod]
    public void RoundTrip_经JSON往返_空闲秒数不变()
    {
        var options = new AppOptions { Assistant = new AssistantOptions { Enabled = true, IdleHangUpSeconds = 120 } };
        var draft = SettingsDraft.From(options);
        var json = JsonSerializer.Serialize(draft.ToOptions(new AppOptions()), AppOptionsJsonContext.Default.AppOptions);
        var restored = SettingsDraft.From(JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions)!);

        Assert.AreEqual(120, restored.AssistantIdleHangUpSeconds);
        Assert.IsTrue(restored.AssistantEnabled);
    }
}
