using System.Text.Json;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 实时出字相关草稿字段（05 §7、语音识别/策划/01）。
/// 只覆盖「开关是否往返」与「默认值」这两件可以脱离界面判定的事：
/// 预览层的渲染与分段时序不在这里，需真机实测。
/// </summary>
[TestClass]
public sealed class SettingsDraftStreamingTests
{
    [TestMethod]
    public void 实时预览默认开启()
    {
        Assert.IsTrue(new AppOptions().Asr.StreamingPreview, "默认应开启：供应商能出中间结果时，边说边出字才是预期体验");
        Assert.IsTrue(SettingsDraft.From(new AppOptions()).AsrStreamingPreview);
    }

    [TestMethod]
    public void 关掉实时预览能往返()
    {
        var options = new AppOptions { Asr = new AsrOptions { StreamingPreview = false } };

        var draft = SettingsDraft.From(options);
        Assert.IsFalse(draft.AsrStreamingPreview);

        var applied = draft.ToOptions(options);
        Assert.IsFalse(applied.Asr.StreamingPreview, "关掉后必须写回配置，否则重启又变回开启");

        var json = JsonSerializer.Serialize(applied, AppOptionsJsonContext.Default.AppOptions);
        var restored = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions)!;
        Assert.IsFalse(restored.Asr.StreamingPreview, "配置往返不能丢这个开关");
    }

    [TestMethod]
    public void 缺该键时直接反序列化落到关闭()
    {
        // 源生成的创建器是全参数构造，缺键时 bool 落到 false，而不是类型默认值。
        // 真正保证老用户升级后仍开启的是 JsonAppSettings 读盘时先用默认值补键；
        // 这条测试把两层分工固定下来：补齐不在这里做（见 JsonAppSettingsTests）。
        const string json = """{"asr":{"engine":"InProcess"}}""";
        var restored = JsonSerializer.Deserialize(json, AppOptionsJsonContext.Default.AppOptions)!;
        Assert.IsFalse(restored.Asr.StreamingPreview);
    }

    [TestMethod]
    public void 实时预览开关不影响其它推理字段()
    {
        var options = new AppOptions
        {
            Asr = new AsrOptions
            {
                Engine = AsrEngineKind.Provider,
                AllowLocalFallback = false,
                WarmupOnStart = false,
            },
        };

        var applied = SettingsDraft.From(options with { Asr = options.Asr with { StreamingPreview = false } })
            .ToOptions(options);

        Assert.IsFalse(applied.Asr.StreamingPreview);
        Assert.AreEqual(AsrEngineKind.Provider, applied.Asr.Engine);
        Assert.IsFalse(applied.Asr.AllowLocalFallback, "只改预览开关，不该连带改回落策略");
        Assert.IsFalse(applied.Asr.WarmupOnStart);
    }

    [TestMethod]
    public void 供应商提交结果区分三种状态()
    {
        Assert.IsTrue(ProviderCommitResult.Nothing.Succeeded);
        Assert.IsNull(ProviderCommitResult.Nothing.ProviderId, "没有选中项时不得改动 provider.active.asr");

        var selected = ProviderCommitResult.Selected("mosslive");
        Assert.IsTrue(selected.Succeeded);
        Assert.AreEqual("mosslive", selected.ProviderId);
        Assert.AreEqual(string.Empty, selected.Error);

        var failed = ProviderCommitResult.Failed("参数不合法");
        Assert.IsFalse(failed.Succeeded, "参数写入失败时页面保存必须中止");
        Assert.AreEqual("参数不合法", failed.Error);
        Assert.IsNull(failed.ProviderId);
    }
}
