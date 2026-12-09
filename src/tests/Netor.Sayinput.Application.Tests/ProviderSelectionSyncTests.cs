using Microsoft.Extensions.Logging;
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

        Assert.AreEqual("mosslive", registry.ActiveId(ProviderSlot.Asr));
    }

    [TestMethod]
    public void 空选择会清掉注册表里的旧值()
    {
        var registry = new RecordingRegistry();
        var options = new AppOptions();

        ProviderSelectionSync.ApplyAll(registry, options, NullLogger.Instance);

        // 按槽位分别断言：两个槽位都已对齐到空选择。
        Assert.AreEqual(string.Empty, registry.ActiveId(ProviderSlot.Asr));
        Assert.AreEqual(string.Empty, registry.ActiveId(ProviderSlot.Realtime));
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
        Assert.AreEqual("mosslive", registry.ActiveId(ProviderSlot.Asr));
    }

    [TestMethod]
    public void ApplyAll把realtime选择写入注册表()
    {
        var registry = new RecordingRegistry();
        var options = new AppOptions
        {
            Assistant = new AssistantOptions { Enabled = true },
            Provider = new ProviderOptions().WithActive(ProviderSlot.Realtime, "echo"),
        };

        ProviderSelectionSync.ApplyAll(registry, options, NullLogger.Instance);

        // Asr 先写、Realtime 后写，注册表最终留下的是 realtime 的值。
        // 注册表按槽位保存，realtime 的值落在 Realtime 槽位。
        Assert.AreEqual("echo", registry.ActiveId(ProviderSlot.Realtime));
    }

    /// <summary>
    /// asr 与 realtime 同时有选择时，注册表按槽位分别保存，后写的 realtime 不得覆盖 asr。
    /// </summary>
    [TestMethod]
    public void asr与realtime同时有选择时两个槽位都进入注册表()
    {
        var registry = new RecordingRegistry();
        var options = new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.Provider },
            Assistant = new AssistantOptions { Enabled = true },
            Provider = new ProviderOptions()
                .WithActive(ProviderSlot.Asr, "mosslive")
                .WithActive(ProviderSlot.Realtime, "echo"),
        };

        ProviderSelectionSync.ApplyAll(registry, options, NullLogger.Instance);

        Assert.AreEqual("mosslive", registry.ActiveId(ProviderSlot.Asr));
        Assert.AreEqual("echo", registry.ActiveId(ProviderSlot.Realtime));
    }

    /// <summary>
    /// 助理关闭但 realtime 有选择：选择照常进注册表，并记 Information 日志说明本轮不建会话。
    /// </summary>
    [TestMethod]
    public void 助理关闭但realtime有选择时记录不建会话的提示日志()
    {
        var registry = new RecordingRegistry();
        var logger = new RecordingLogger();
        var options = new AppOptions
        {
            Assistant = new AssistantOptions { Enabled = false },
            Provider = new ProviderOptions().WithActive(ProviderSlot.Realtime, "echo"),
        };

        ProviderSelectionSync.ApplyAll(registry, options, logger);

        Assert.AreEqual("echo", registry.ActiveId(ProviderSlot.Realtime));
        Assert.AreEqual(LogLevel.Information, logger.Level);
        StringAssert.Contains(logger.Message, "已记录实时供应商选择");
        StringAssert.Contains(logger.Message, "assistant.enabled=false");
        StringAssert.Contains(logger.Message, "不建助理会话");
        StringAssert.Contains(logger.Message, "echo");
    }

    [TestMethod]
    public void 助理启用且未选实时供应商时记录回落听写日志()
    {
        var registry = new RecordingRegistry();
        var logger = new RecordingLogger();
        var options = new AppOptions
        {
            Assistant = new AssistantOptions { Enabled = true, AllowDictationFallback = true },
        };

        ProviderSelectionSync.ApplyAll(registry, options, logger);

        StringAssert.Contains(logger.Message, "回落到听写");
        Assert.IsFalse(logger.Message.Contains("会报错"), logger.Message);
    }

    [TestMethod]
    public void 助理启用未选实时供应商且关闭回落时记录报错提示日志()
    {
        var registry = new RecordingRegistry();
        var logger = new RecordingLogger();
        var options = new AppOptions
        {
            Assistant = new AssistantOptions { Enabled = true, AllowDictationFallback = false },
        };

        ProviderSelectionSync.ApplyAll(registry, options, logger);

        StringAssert.Contains(logger.Message, "会报错");
        Assert.IsFalse(logger.Message.Contains("回落到听写"), logger.Message);
    }

    [TestMethod]
    public void asr为空提前返回时仍同步realtime()
    {
        var registry = new RecordingRegistry();
        var options = new AppOptions
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.Provider },
            Provider = new ProviderOptions().WithActive(ProviderSlot.Realtime, "echo"),
        };

        ProviderSelectionSync.ApplyAll(registry, options, NullLogger.Instance);

        Assert.AreEqual("echo", registry.ActiveId(ProviderSlot.Realtime));
    }

    /// <summary>记录最近一条日志的级别与格式化文本。</summary>
    private sealed class RecordingLogger : ILogger
    {
        public LogLevel Level { get; private set; }

        public string Message { get; private set; } = string.Empty;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Level = logLevel;
            Message = formatter(state, exception);
        }
    }

    /// <summary>按槽位记录 SetActive；其余成员不参与本用例。</summary>
    private sealed class RecordingRegistry : IProviderRegistry
    {
        private readonly Dictionary<ProviderSlot, string> _bySlot = [];

        public string ActiveId(ProviderSlot slot) => _bySlot.TryGetValue(slot, out var id) ? id : string.Empty;

        public IReadOnlyList<RegisteredProvider> Scan() => [];

        public IReadOnlyList<RegisteredProvider> Providers => [];

        public ProviderDescriptor? Active(ProviderSlot slot) => null;

        public void SetActive(ProviderSlot slot, string? providerId)
        {
            _bySlot[slot] = providerId ?? string.Empty;
        }
    }
}
