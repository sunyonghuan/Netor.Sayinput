using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// <see cref="JsonAppSettingsTests" /> 的供应商槽位分部：引擎已不走供应商时，陈旧的 <c>provider.active</c> 选择在加载、保存各阶段的清理行为。
/// </summary>
public sealed partial class JsonAppSettingsTests
{
    [TestMethod]
    public void Ctor_StaleProviderSelection_ShouldBeClearedOnLoad()
    {
        // 脏值：引擎已改回进程内，provider.active.asr 还留着「mosslive」。
        // 这份残留不会被任何代码读到，却会让读配置的人以为仍走供应商，启动时直接清掉。
        File.WriteAllText(
            ConfigPath,
            "{\"schemaVersion\":2,\"asr\":{\"engine\":\"InProcess\"},\"provider\":{\"active\":{\"asr\":\"mosslive\"}}}");

        var settings = Create();

        Assert.AreEqual(string.Empty, settings.Current.Provider.ActiveFor(ProviderSlot.Asr));

        // 必须落盘：只在内存里清，下次启动还得再清一次。
        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        Assert.AreEqual(
            string.Empty,
            document.RootElement.GetProperty("provider").GetProperty("active").GetProperty("asr").GetString());
    }

    [TestMethod]
    public void Ctor_ProviderEngineSelection_ShouldBeKeptOnLoad()
    {
        // 对照组：引擎就是供应商时这条选择有实际作用，清理必须放过它。
        File.WriteAllText(
            ConfigPath,
            "{\"schemaVersion\":2,\"asr\":{\"engine\":\"Provider\"},\"provider\":{\"active\":{\"asr\":\"mosslive\"}}}");

        var settings = Create();

        Assert.AreEqual("mosslive", settings.Current.Provider.ActiveFor(ProviderSlot.Asr));
    }

    [TestMethod]
    public async Task SaveAsync_StaleProviderSelection_ShouldBeCleared()
    {
        // 用户在设置页把引擎从供应商改回进程内：保存时把选择一并清掉，
        // 否则写进文件的仍是一条永不生效的选择。
        var settings = Create();
        var stale = settings.Current with
        {
            Asr = new AsrOptions { Engine = AsrEngineKind.InProcess },
            Provider = new ProviderOptions().WithActive(ProviderSlot.Asr, "mosslive"),
        };

        await settings.SaveAsync(stale, CancellationToken.None);

        Assert.AreEqual(string.Empty, settings.Current.Provider.ActiveFor(ProviderSlot.Asr), "内存快照应同步清理");

        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        Assert.AreEqual(
            string.Empty,
            document.RootElement.GetProperty("provider").GetProperty("active").GetProperty("asr").GetString());
    }

    [TestMethod]
    public void Ctor_BootstrapRead_ShouldNotRewriteStaleSelection()
    {
        // 程序引导阶段用 NullLogger 预读一次（只为拿日志目录）。那里的 logger 是空实现，
        // 若让它改盘，用户配置被改却没有任何日志痕迹——自愈必须留给带真实 logger 的实例。
        const string original =
            "{\"schemaVersion\":2,\"asr\":{\"engine\":\"InProcess\"},\"provider\":{\"active\":{\"asr\":\"mosslive\"}}}";
        File.WriteAllText(ConfigPath, original);

        var settings = CreateBootstrap();

        // 内存里照样是脏值：引导预读不负责清理，只负责读。
        Assert.AreEqual("mosslive", settings.Current.Provider.ActiveFor(ProviderSlot.Asr));

        using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
        Assert.AreEqual(
            "mosslive",
            document.RootElement.GetProperty("provider").GetProperty("active").GetProperty("asr").GetString(),
            "引导预读不得改盘");
    }

}
