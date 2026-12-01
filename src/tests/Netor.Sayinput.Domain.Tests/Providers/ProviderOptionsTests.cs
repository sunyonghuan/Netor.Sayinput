using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Tests.Providers;

/// <summary>
/// 活动供应商配置（05 §7.3、07 §2.2 的 <c>provider.active.asr</c>）。
/// 选择只存在一处：<see cref="AppOptions.Provider"/>，不回落到 asr 对象里。
/// </summary>
[TestClass]
public sealed class ProviderOptionsTests
{
    [TestMethod]
    public void 默认只登记asr槽位且为空()
    {
        var options = new ProviderOptions();

        Assert.AreEqual(string.Empty, options.ActiveFor(ProviderSlot.Asr));
        Assert.IsTrue(options.Active.ContainsKey(ProviderSlotNames.Asr));
    }

    [TestMethod]
    public void 未知槽位读取返回空串()
    {
        var options = new ProviderOptions();

        Assert.AreEqual(string.Empty, options.ActiveFor(ProviderSlot.Unknown));
    }

    [TestMethod]
    public void 写入asr槽位保留其他槽位()
    {
        var options = new ProviderOptions
        {
            Active = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ProviderSlotNames.Asr] = string.Empty,
                ["tts"] = "some-tts",
            },
        };

        var next = options.WithActive(ProviderSlot.Asr, "echo");

        Assert.AreEqual("echo", next.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual("some-tts", next.Active["tts"]);
    }

    [TestMethod]
    public void 写入空串等价于清空选择()
    {
        var options = new ProviderOptions().WithActive(ProviderSlot.Asr, "echo");
        var cleared = options.WithActive(ProviderSlot.Asr, null);

        Assert.AreEqual(string.Empty, cleared.ActiveFor(ProviderSlot.Asr));
    }

    [TestMethod]
    public void 写入不修改原实例()
    {
        var original = new ProviderOptions();
        _ = original.WithActive(ProviderSlot.Asr, "echo");

        Assert.AreEqual(string.Empty, original.ActiveFor(ProviderSlot.Asr));
    }

    [TestMethod]
    public void 未知槽位写入原样返回()
    {
        var original = new ProviderOptions();
        var next = original.WithActive(ProviderSlot.Unknown, "echo");

        Assert.AreSame(original, next);
    }

    [TestMethod]
    public void 默认配置序列化包含provider对象()
    {
        var options = new AppOptions();
        var provider = options.Provider;

        Assert.IsNotNull(provider);
        Assert.AreEqual(string.Empty, provider.ActiveFor(ProviderSlot.Asr));
    }
}
