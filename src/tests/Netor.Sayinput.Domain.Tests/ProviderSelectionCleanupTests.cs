using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 清理引擎不会读取的供应商选择（自愈，见 <see cref="ProviderSelectionCleanup"/>）。
/// 回归：用户选过供应商后把 <c>asr.engine</c> 改回 <see cref="AsrEngineKind.InProcess"/>，
/// <c>provider.active.asr</c> 会作为永不生效的残留留在配置里，读配置的人会以为仍走供应商。
/// </summary>
[TestClass]
public sealed class ProviderSelectionCleanupTests
{
    private static AppOptions WithEngine(AsrEngineKind engine, string provider) => new()
    {
        Asr = new AsrOptions { Engine = engine },
        Provider = new ProviderOptions().WithActive(ProviderSlot.Asr, provider),
    };

    [TestMethod]
    public void 进程内引擎带供应商选择时清空()
    {
        var cleared = ProviderSelectionCleanup.Normalize(
            WithEngine(AsrEngineKind.InProcess, "mosslive"),
            out var clearedProvider);

        Assert.IsNotNull(cleared, "进程内引擎不应保留供应商选择");
        Assert.AreEqual("mosslive", clearedProvider, "应回报被清掉的原值，供日志说明清的是什么");
        Assert.AreEqual(string.Empty, cleared.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(AsrEngineKind.InProcess, cleared.Asr.Engine, "只清选择，不动引擎");
    }

    [TestMethod]
    public void Http引擎带供应商选择时清空()
    {
        var cleared = ProviderSelectionCleanup.Normalize(
            WithEngine(AsrEngineKind.Http, "echo"),
            out _);

        Assert.IsNotNull(cleared, "HTTP 降级同样不读供应商选择");
        Assert.AreEqual(string.Empty, cleared.Provider.ActiveFor(ProviderSlot.Asr));
    }

    [TestMethod]
    public void 供应商引擎保留选择()
    {
        var cleared = ProviderSelectionCleanup.Normalize(
            WithEngine(AsrEngineKind.Provider, "mosslive"),
            out var clearedProvider);

        Assert.IsNull(cleared, "引擎就是供应商，选择此刻有实际作用");
        Assert.AreEqual(string.Empty, clearedProvider, "未清理时不应回报值");
    }

    [TestMethod]
    public void 本来就没选时不做任何事()
    {
        var cleared = ProviderSelectionCleanup.Normalize(
            WithEngine(AsrEngineKind.InProcess, string.Empty),
            out _);

        Assert.IsNull(cleared, "没得清就别回写，避免每次启动都白写一遍文件");
    }

    [TestMethod]
    public void 清空后不修改入参()
    {
        var original = WithEngine(AsrEngineKind.InProcess, "mosslive");

        _ = ProviderSelectionCleanup.Normalize(original, out _);

        // record 是不可变快照，调用方可能还拿着它作比较；清理必须是「返回新值」而非就地改。
        Assert.AreEqual("mosslive", original.Provider.ActiveFor(ProviderSlot.Asr));
    }

    [TestMethod]
    public void 清理只动Asr槽位()
    {
        var options = new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.InProcess },
            Provider = new ProviderOptions
            {
                Active = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [ProviderSlotNames.Asr] = "mosslive",
                    ["tts"] = "some-tts",
                },
            },
        };

        var cleared = ProviderSelectionCleanup.Normalize(options, out _);

        Assert.IsNotNull(cleared);
        Assert.AreEqual(string.Empty, cleared.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual("some-tts", cleared.Provider.Active["tts"], "其他槽位不归这里管，必须原样保留");
    }

    private static AppOptions WithAssistant(bool enabled, string realtime) => new()
    {
        Assistant = new AssistantOptions { Enabled = enabled },
        Provider = new ProviderOptions().WithActive(ProviderSlot.Realtime, realtime),
    };

    [TestMethod]
    public void 助理未启用时清空realtime选择()
    {
        var cleared = ProviderSelectionCleanup.Normalize(WithAssistant(false, "echo"), out var clearedProvider);

        Assert.IsNotNull(cleared, "助理关闭后 realtime 选择不会被读到，属于残留");
        Assert.AreEqual("echo", clearedProvider);
        Assert.AreEqual(string.Empty, cleared.Provider.ActiveFor(ProviderSlot.Realtime));
        Assert.IsFalse(cleared.Assistant.Enabled, "只清选择，不动开关");
    }

    [TestMethod]
    public void 助理启用时保留realtime选择()
    {
        var cleared = ProviderSelectionCleanup.Normalize(WithAssistant(true, "echo"), out var clearedProvider);

        Assert.IsNull(cleared, "助理开启时 realtime 选择有实际作用");
        Assert.AreEqual(string.Empty, clearedProvider, "未清理时不应回报值");
    }

    [TestMethod]
    public void 供应商引擎且助理关闭时只清realtime()
    {
        var options = new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.Provider },
            Assistant = new AssistantOptions { Enabled = false },
            Provider = new ProviderOptions()
                .WithActive(ProviderSlot.Asr, "mosslive")
                .WithActive(ProviderSlot.Realtime, "echo"),
        };

        var cleared = ProviderSelectionCleanup.Normalize(options, out var clearedProvider);

        Assert.IsNotNull(cleared);
        Assert.AreEqual("mosslive", cleared.Provider.ActiveFor(ProviderSlot.Asr), "引擎为供应商时 asr 选择必须保留");
        Assert.AreEqual(string.Empty, cleared.Provider.ActiveFor(ProviderSlot.Realtime));
        Assert.AreEqual("echo", clearedProvider);
    }

    [TestMethod]
    public void 两个槽位同时被清时用分号拼接回报()
    {
        var options = new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.InProcess },
            Assistant = new AssistantOptions { Enabled = false },
            Provider = new ProviderOptions()
                .WithActive(ProviderSlot.Asr, "mosslive")
                .WithActive(ProviderSlot.Realtime, "echo"),
        };

        var cleared = ProviderSelectionCleanup.Normalize(options, out var clearedProvider);

        Assert.IsNotNull(cleared);
        Assert.AreEqual("mosslive;echo", clearedProvider);
        Assert.AreEqual(string.Empty, cleared.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual(string.Empty, cleared.Provider.ActiveFor(ProviderSlot.Realtime));
    }
}
