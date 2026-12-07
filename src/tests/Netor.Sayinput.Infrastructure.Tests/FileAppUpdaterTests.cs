using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Update;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class FileAppUpdaterTests
{
    private string _root = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "sayinput-updater-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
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
    public async Task DownloadAsync_ShouldStoreVerifiedPackageOutsideModels()
    {
        var package = new byte[] { 1, 2, 3, 4 };
        var hash = Sha256File.Compute(WriteTemp(package));
        var feed = new UpdateFeed
        {
            Version = "9.9.9",
            Url = "https://example.test/app.pkg",
            Bytes = package.Length,
            Sha256 = hash,
        };
        var transport = new MemoryTransport
        {
            Feed = JsonSerializer.Serialize(feed, PlatformJsonContext.Default.UpdateFeed),
            Package = package,
        };
        var updater = Create(transport, enabled: true);

        var check = await updater.CheckAsync(CancellationToken.None);
        var downloaded = await updater.DownloadAsync(check.Offer!, CancellationToken.None);

        Assert.AreEqual(UpdateCheckStatus.Available, check.Status);
        Assert.IsTrue(downloaded.Succeeded, downloaded.Detail);
        Assert.IsTrue(updater.HasPending);
        Assert.IsTrue(downloaded.PackagePath.Contains("updates", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(downloaded.PackagePath.Contains("models", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task CheckAsync_ShouldStayDisabledByDefault()
    {
        var updater = Create(new MemoryTransport(), enabled: false);

        var check = await updater.CheckAsync(CancellationToken.None);

        Assert.AreEqual(UpdateCheckStatus.Disabled, check.Status);
        Assert.IsFalse(updater.HasPending);
    }

    private FileAppUpdater Create(MemoryTransport transport, bool enabled, string edition = "")
    {
        var options = new AppOptions
        {
            Update = new UpdateOptions { Enabled = enabled, FeedUrl = "https://example.test/feed.json" },
        };
        return new FileAppUpdater(
            Path.Combine(_root, "install"),
            Path.Combine(_root, "user"),
            new FixedSettings(options),
            NullLogger<FileAppUpdater>.Instance,
            transport,
            "1.0.0",
            edition);
    }

    [TestMethod]
    public async Task CheckAsync_FeedEditionMismatch_ShouldNotOfferUpdate()
    {
        // 线上卷升成本地卷会失去本地推理，且旧目录不会被删，升级后变成半残缺；
        // 所以清单声明了卷名就必须同类才能升。
        var transport = new MemoryTransport
        {
            Feed = JsonSerializer.Serialize(
                new UpdateFeed
                {
                    Version = "9.9.9",
                    Url = "https://example.test/app.pkg",
                    Bytes = 1,
                    Sha256 = new string('a', 64),
                    Edition = EditionNames.Local,
                },
                PlatformJsonContext.Default.UpdateFeed),
            Package = [1],
        };
        var updater = Create(transport, enabled: true, edition: EditionNames.Online);

        var check = await updater.CheckAsync(CancellationToken.None);

        Assert.AreEqual(UpdateCheckStatus.UpToDate, check.Status);
        Assert.IsNull(check.Offer);
    }

    [TestMethod]
    public async Task CheckAsync_FeedEditionMatch_ShouldOfferUpdate()
    {
        var transport = new MemoryTransport
        {
            Feed = JsonSerializer.Serialize(
                new UpdateFeed
                {
                    Version = "9.9.9",
                    Url = "https://example.test/app.pkg",
                    Bytes = 1,
                    Sha256 = new string('a', 64),
                    Edition = EditionNames.Online,
                },
                PlatformJsonContext.Default.UpdateFeed),
            Package = [1],
        };
        var updater = Create(transport, enabled: true, edition: EditionNames.Online);

        var check = await updater.CheckAsync(CancellationToken.None);

        Assert.AreEqual(UpdateCheckStatus.Available, check.Status);
        Assert.IsNotNull(check.Offer);
    }

    [TestMethod]
    public async Task CheckAsync_FeedWithoutEdition_ShouldStillOfferUpdate()
    {
        // 尚未分卷部署的旧 feed 不带 edition：退回旧行为，不能因为缺字段就断掉更新。
        var transport = new MemoryTransport
        {
            Feed = JsonSerializer.Serialize(
                new UpdateFeed
                {
                    Version = "9.9.9",
                    Url = "https://example.test/app.pkg",
                    Bytes = 1,
                    Sha256 = new string('a', 64),
                },
                PlatformJsonContext.Default.UpdateFeed),
            Package = [1],
        };
        var updater = Create(transport, enabled: true, edition: EditionNames.Online);

        var check = await updater.CheckAsync(CancellationToken.None);

        Assert.AreEqual(UpdateCheckStatus.Available, check.Status);
    }


    private string WriteTemp(byte[] package)
    {
        var path = Path.Combine(_root, "sample.bin");
        File.WriteAllBytes(path, package);
        return path;
    }

    private sealed class MemoryTransport : IUpdateTransport
    {
        public string Feed { get; init; } = "";

        public byte[] Package { get; init; } = [];

        public Task<string> GetStringAsync(string url, CancellationToken ct) => Task.FromResult(Feed);

        public Task CopyToFileAsync(string url, string destination, CancellationToken ct)
        {
            var parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.WriteAllBytes(destination, Package);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedSettings(AppOptions current) : IAppSettings
    {
        public AppOptions Current { get; } = current;

        public event EventHandler<AppOptions>? Changed
        {
            add { }
            remove { }
        }

        public AppOptions Reload() => Current;

        public Task SaveAsync(AppOptions options, CancellationToken ct) => Task.CompletedTask;
    }
}
