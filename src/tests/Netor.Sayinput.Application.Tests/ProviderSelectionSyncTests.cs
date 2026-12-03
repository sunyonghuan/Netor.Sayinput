using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.Providers;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Application.Tests;

/// <summary>
/// 配置里的 <c>provider.active.asr</c> 必须搬进注册表（05 §7.3）。
/// 回归用例：注册表只持内存字典，曾经没有任何调用点，导致日志一直报
/// 「未选择可用的语音供应商」而配置里明明写着自己的选择。
/// </summary>
[TestClass]
public sealed class ProviderSelectionSyncTests
{
    [TestMethod]
    public void 启动时把配置里的选择写进注册表()
    {
        var registry = new RecordingRegistry();
        var options = new AppOptions
        {
            Provider = new ProviderOptions().WithActive(ProviderSlot.Asr, "mosslive"),
        };

        ProviderSelectionSync.ApplyAll(registry, options, NullLogger.Instance);

        Assert.AreEqual("mosslive", registry.LastSet);
    }

    [TestMethod]
    public void 空选择会清掉注册表里的旧值()
    {
        var registry = new RecordingRegistry();
        var options = new AppOptions();

        ProviderSelectionSync.ApplyAll(registry, options, NullLogger.Instance);

        Assert.AreEqual(string.Empty, registry.LastSet);
    }

    [TestMethod]
    public void 引擎不是供应商时也记录选择但说明本轮不走供应商()
    {
        var registry = new RecordingRegistry();
        var options = new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.InProcess },
            Provider = new ProviderOptions().WithActive(ProviderSlot.Asr, "mosslive"),
        };

        ProviderSelectionSync.ApplyAll(registry, options, NullLogger.Instance);

        // 选择照样写进注册表：用户可能只是暂时切回进程内，不该顺手丢掉选择。
        Assert.AreEqual("mosslive", registry.LastSet);
    }

    /// <summary>只记录最后一次 SetActive，其余成员不参与本用例。</summary>
    private sealed class RecordingRegistry : IProviderRegistry
    {
        public string? LastSet { get; private set; } = "(未调用)";

        public IReadOnlyList<RegisteredProvider> Scan() => [];

        public IReadOnlyList<RegisteredProvider> Providers => [];

        public ProviderDescriptor? Active(ProviderSlot slot) => null;

        public void SetActive(ProviderSlot slot, string? providerId) => LastSet = providerId ?? string.Empty;
    }
}
