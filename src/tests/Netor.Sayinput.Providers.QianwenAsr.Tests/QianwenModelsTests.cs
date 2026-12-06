using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Providers.QianwenAsr;

namespace Netor.Sayinput.Providers.QianwenAsr.Tests;

/// <summary>
/// 模型候选清单的回归：清单里出现的每个 ID 都必须真的能识别出文本。
/// <para>
/// 背景：早先清单里列了 <c>qwen3-asr-flash-realtime</c>，本机实测能连、能回 <c>task-started</c>，
/// 但一送音频就逐帧回 <c>invalid_value</c>，全程零文本。主进程于是每句都报「这句没听清」，
/// 而设置页「测试连接」因为只等到握手就返回成功，把用户彻底带偏。
/// 这组断言锁住两件事：清单里不再有实测不可用的 ID；那些 ID 会被配置校验直接拦住。
/// </para>
/// <para>
/// 只断言代码内的静态契约，不访问网络，属单元测试。
/// </para>
/// </summary>
[TestClass]
public sealed class QianwenModelsTests
{
    /// <summary>
    /// 本机实测在本接口上完全无法识别的模型 ID。任何一个都不许出现在下拉候选里，
    /// 否则用户选中后每句话都会失败。
    /// </summary>
    private static readonly string[] MeasuredUnusable =
    [
        "qwen3-asr-flash-realtime",
        "qwen3-asr-flash",
    ];

    [TestMethod]
    public void 候选清单不含实测不可用的模型()
    {
        var choices = QianwenModels.BuildChoices();

        foreach (var id in MeasuredUnusable)
        {
            Assert.IsFalse(
                choices.Any(choice => string.Equals(choice.Value, id, StringComparison.OrdinalIgnoreCase)),
                $"{id} 实测无法识别出文本，不能出现在候选清单里；用户在设置页选中它就会每句都失败。");
        }
    }

    [TestMethod]
    public void 候选清单首项是推荐模型()
    {
        var choices = QianwenModels.BuildChoices();

        Assert.IsTrue(choices.Length > 0, "候选清单不能为空，否则设置页模型下拉没有可选项。");
        Assert.AreEqual(QianwenModels.Recommended, choices[0].Value, "推荐模型必须排在第一位。");
    }

    [TestMethod]
    public void 候选清单里的每一项都能通过配置校验()
    {
        // 清单与校验必须一致：清单里允许选的，校验就不能拦。
        // 反过来更致命——清单里列了校验会拦的 ID，用户选了也不能保存。
        foreach (var choice in QianwenModels.BuildChoices())
        {
            Assert.IsFalse(
                QianwenModels.IsKnownUnsupported(choice.Value),
                $"{choice.Value} 在候选清单里，却被 IsKnownUnsupported 判为不可用，两者矛盾。");
        }
    }

    [TestMethod]
    public void 实测不可用的模型被判为不支持()
    {
        foreach (var id in MeasuredUnusable)
        {
            Assert.IsTrue(
                QianwenModels.IsKnownUnsupported(id),
                $"{id} 实测不可用，必须被 IsKnownUnsupported 拦下，否则用户能保存一个永远识别不出字的配置。");
        }
    }

    [TestMethod]
    public void 已知不兼容的模型族仍被拦截()
    {
        // 这三个族走另一套协议与路径，配置在本接口只会收到鉴权或报文错误。
        Assert.IsTrue(QianwenModels.IsKnownUnsupported("fun-asr-realtime"));
        Assert.IsTrue(QianwenModels.IsKnownUnsupported("paraformer-realtime-v2"));
        Assert.IsTrue(QianwenModels.IsKnownUnsupported("sensevoice-small"));
    }

    [TestMethod]
    public void 推荐模型不被判为不支持()
    {
        Assert.IsFalse(QianwenModels.IsKnownUnsupported(QianwenModels.Recommended));
        Assert.IsFalse(QianwenModels.IsKnownUnsupported(QianwenModels.Streaming));
    }

    [TestMethod]
    public void 用户当前模型不在清单时补到第二位而不顶掉推荐项()
    {
        const string custom = "my-custom-asr-model";

        var choices = QianwenModels.BuildChoices(custom);

        Assert.AreEqual(QianwenModels.Recommended, choices[0].Value);
        Assert.AreEqual(custom, choices[1].Value, "用户正在用的模型要留在可见位置，否则下拉一打开就被冲掉。");
    }
}
