using System.Text.Json;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Hotwords;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class HistoryHotwordProviderTests
{
    private string _root = string.Empty;
    private string _userData = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "sayinput-history-" + Guid.NewGuid().ToString("N"));
        _userData = Path.Combine(_root, "userdata");
        Directory.CreateDirectory(_userData);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [TestMethod]
    public async Task RecordSent_DoesNotBiasUntilDistill()
    {
        var settings = new MemorySettings(Enabled());
        var provider = Create(settings);

        provider.RecordSent("项目甲，项目乙。");

        Assert.AreEqual(0, provider.Capture().HistoryTerms.Count);
        var stored = ReadStore();
        CollectionAssert.AreEqual(new[] { "项目甲，项目乙。" }, stored.Pending.ToArray());
        Assert.AreEqual(0, stored.Learned.Count);

        await provider.DistillAsync(() => true, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "项目甲", "项目乙" }, provider.Capture().HistoryTerms.ToArray());
        stored = ReadStore();
        Assert.AreEqual(0, stored.Pending.Count);
        CollectionAssert.AreEqual(new[] { "项目甲", "项目乙" }, stored.Learned.ToArray());
    }

    [TestMethod]
    public async Task Distill_StoppedOrCancelled_LeavesStoreUntouched()
    {
        var provider = Create(Enabled());
        provider.RecordSent("项目甲");

        await provider.DistillAsync(() => false, CancellationToken.None);
        await provider.DistillAsync(() => true, new CancellationToken(canceled: true));

        Assert.AreEqual(0, provider.Capture().HistoryTerms.Count);
        CollectionAssert.AreEqual(new[] { "项目甲" }, ReadStore().Pending.ToArray());
    }

    [TestMethod]
    public async Task Reload_KeepsLearnedAndFinishesPending()
    {
        var first = Create(Enabled());
        first.RecordSent("先发送");
        await first.DistillAsync(() => true, CancellationToken.None);
        first.RecordSent("后发送");

        var second = Create(Enabled());
        CollectionAssert.AreEqual(new[] { "先发送" }, second.Capture().HistoryTerms.ToArray());
        await second.DistillAsync(() => true, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "后发送", "先发送" }, second.Capture().HistoryTerms.ToArray());
    }

    [TestMethod]
    public void HistoryDisabled_IgnoresRecordAndHidesLearned()
    {
        var settings = new MemorySettings(Enabled());
        var provider = Create(settings);
        provider.RecordSent("项目甲");
        settings.Update(Disabled());

        provider.RecordSent("项目乙");

        Assert.AreEqual(0, provider.Capture().HistoryTerms.Count);
        CollectionAssert.AreEqual(new[] { "项目甲" }, ReadStore().Pending.ToArray());
    }

    [TestMethod]
    public void CorruptFile_DoesNotThrow()
    {
        File.WriteAllText(Path.Combine(_userData, "hotwords.json"), "{");

        var provider = Create(Enabled());

        Assert.AreEqual(0, provider.Capture().HistoryTerms.Count);
    }

    [TestMethod]
    public void RecordSent_SkipsDuplicateAndUselessText()
    {
        var provider = Create(Enabled());

        provider.RecordSent("项目甲");
        provider.RecordSent("项目甲");
        provider.RecordSent("。");
        provider.RecordSent("甲");

        CollectionAssert.AreEqual(new[] { "项目甲" }, ReadStore().Pending.ToArray());
    }

    private FileHotwordProvider Create(AppOptions options) => Create(new MemorySettings(options));

    private FileHotwordProvider Create(MemorySettings settings) =>
        new(settings, new PathResolver(Path.Combine(_root, "install"), _userData), new BiasComposer());

    private HotwordStoreFile ReadStore()
    {
        var json = File.ReadAllText(Path.Combine(_userData, "hotwords.json"));
        return JsonSerializer.Deserialize(json, HotwordStoreJson.Context.HotwordStoreFile) ?? new HotwordStoreFile();
    }

    private static AppOptions Enabled() => new()
    {
        Hotwords = new HotwordOptions { HistoryEnabled = true, StaticFile = " " },
    };

    private static AppOptions Disabled() => new()
    {
        Hotwords = new HotwordOptions { HistoryEnabled = false, StaticFile = " " },
    };

    private sealed class MemorySettings : IAppSettings
    {
        public MemorySettings(AppOptions current) => Current = current;

        public AppOptions Current { get; private set; }

        public void Update(AppOptions options) => Current = options;

        public Task SaveAsync(AppOptions options, CancellationToken ct)
        {
            Current = options;
            return Task.CompletedTask;
        }

        public AppOptions Reload() => Current;

        public event EventHandler<AppOptions>? Changed { add { } remove { } }
    }
}
