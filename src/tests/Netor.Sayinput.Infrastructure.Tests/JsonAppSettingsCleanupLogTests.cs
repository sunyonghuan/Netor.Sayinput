using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// <see cref="JsonAppSettings"/> 清理残留供应商选择时的日志：按实际被清的槽位如实记录，
/// realtime 选择不再被清理，只清 asr 时不能写成清了 realtime（被测：<c>JsonAppSettings.SaveAsync</c> / <c>Load</c>）。
/// 独立于 <see cref="JsonAppSettingsTests"/> 成文件，是为了守住单文件 400 行上限。
/// </summary>
[TestClass]
public sealed class JsonAppSettingsCleanupLogTests
{
    private string _directory = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sayinput-cleanup-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string ConfigPath => Path.Combine(_directory, "config.json");

    private JsonAppSettings Create(ILogger<JsonAppSettings> logger) =>
        new(ConfigPath, [new V1ToV2ConfigMigrator()], logger);

    /// <summary>
    /// 保存路径不清 realtime：助理关闭、asr 引擎为供应商，两个选择都有效。
    /// 不得出现任何清理日志，realtime 与 asr 的值原样保留。
    /// </summary>
    [TestMethod]
    public async Task SaveAsync_AssistantDisabled_ShouldKeepRealtimeAndLogNothing()
    {
        var logger = new InformationListLogger();
        var settings = Create(logger);
        var options = settings.Current with
        {
            Assistant = new AssistantOptions { Enabled = false },
            Asr = new AsrOptions { Engine = AsrEngineKind.Provider },
            Provider = new ProviderOptions()
                .WithActive(ProviderSlot.Asr, "dicta")
                .WithActive(ProviderSlot.Realtime, "echo"),
        };

        await settings.SaveAsync(options, CancellationToken.None);

        var text = string.Join("\n", logger.Messages);
        Assert.IsFalse(text.Contains("已清空 provider.active.realtime"), text);
        Assert.IsFalse(text.Contains("已清空 provider.active.asr"), text);
        Assert.AreEqual("dicta", settings.Current.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual("echo", settings.Current.Provider.ActiveFor(ProviderSlot.Realtime), "助理关闭不清空 realtime 选择");
    }

    /// <summary>
    /// 只清 asr（加载自愈）：引擎为进程内、助理开启。日志须含「已清空 provider.active.asr」，
    /// 不得含「已清空 provider.active.realtime」，且 realtime 的值不变。
    /// </summary>
    [TestMethod]
    public void Load_OnlyAsrStale_ShouldLogAsrOnly()
    {
        File.WriteAllText(
            ConfigPath,
            """{ "schemaVersion": 2, "assistant": { "enabled": true }, "asr": { "engine": "InProcess" }, "provider": { "active": { "asr": "dicta", "realtime": "echo" } } }""");
        var logger = new InformationListLogger();

        var settings = Create(logger);

        var text = string.Join("\n", logger.Messages);
        StringAssert.Contains(text, "已清空 provider.active.asr");
        Assert.IsFalse(text.Contains("已清空 provider.active.realtime"), text);
        Assert.AreEqual(string.Empty, settings.Current.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual("echo", settings.Current.Provider.ActiveFor(ProviderSlot.Realtime));
    }

    /// <summary>只记录 Information 日志的格式化文本。</summary>
    private sealed class InformationListLogger : ILogger<JsonAppSettings>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
