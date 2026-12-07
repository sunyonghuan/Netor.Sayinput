using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Update;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class UpdatePackageApplierTests
{
    private string _root = string.Empty;
    private string _install = string.Empty;
    private string _updates = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "sayinput-update-" + Guid.NewGuid().ToString("N"));
        _install = Path.Combine(_root, "install");
        _updates = Path.Combine(_root, "updates");
        Directory.CreateDirectory(_install);
        Directory.CreateDirectory(_updates);
        File.WriteAllText(Path.Combine(_install, "app.txt"), "old");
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
    public void Apply_ShouldReplaceAppFilesAndSkipProtectedRoots()
    {
        var package = CreatePackage();
        WritePending(package, Sha256File.Compute(package));
        var applier = Create();
        var data = Directory.CreateDirectory(Path.Combine(_install, "data")).FullName;
        File.WriteAllText(Path.Combine(data, "config.json"), "user");
        var backupCalled = false;

        var result = applier.Apply(() => backupCalled = true);

        Assert.IsTrue(result.Succeeded, result.Detail);
        Assert.IsTrue(backupCalled);
        Assert.AreEqual("user", File.ReadAllText(Path.Combine(data, "config.json")));
        Assert.IsFalse(File.Exists(Path.Combine(data, "new.txt")));
        Assert.IsFalse(Directory.Exists(Path.Combine(_updates, "backup", "9.9.9", "data")));
        Assert.AreEqual("new", File.ReadAllText(Path.Combine(_install, "app.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(_install, "models", "secret.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(_install, "updates", "nope.txt")));
        Assert.IsFalse(File.Exists(applier.PendingPath));
        Assert.IsTrue(File.Exists(applier.AppliedPath));
    }

    [TestMethod]
    public void Apply_ShouldRejectHashMismatchWithoutChangingFiles()
    {
        var package = CreatePackage();
        WritePending(package, "0000");

        var result = Create().Apply(null);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("old", File.ReadAllText(Path.Combine(_install, "app.txt")));
    }

    [TestMethod]
    public void RollbackLast_ShouldRestoreBackup()
    {
        var package = CreatePackage();
        WritePending(package, Sha256File.Compute(package));
        var applier = Create();
        Assert.IsTrue(applier.Apply(null).Succeeded, "安装应成功");

        var rolled = applier.RollbackLast();

        Assert.IsTrue(rolled.RolledBack, rolled.Detail);
        Assert.AreEqual("old", File.ReadAllText(Path.Combine(_install, "app.txt")));
        Assert.IsFalse(File.Exists(applier.AppliedPath));
    }

    [TestMethod]
    public void RollbackLast_ShouldIgnoreUserDataInLegacyBackupAndCreatedList()
    {
        var data = Directory.CreateDirectory(Path.Combine(_install, "data")).FullName;
        File.WriteAllText(Path.Combine(data, "config.json"), "current");
        File.WriteAllText(Path.Combine(data, "notes.txt"), "keep");
        var backup = Path.Combine(_updates, "backup", "legacy");
        Directory.CreateDirectory(Path.Combine(backup, "data"));
        File.WriteAllText(Path.Combine(backup, "data", "config.json"), "stale");
        var applied = new AppliedUpdate { BackupDirectory = backup, Created = ["data/notes.txt", "app.txt"] };
        var applier = Create();
        File.WriteAllText(applier.AppliedPath, JsonSerializer.Serialize(applied, PlatformJsonContext.Default.AppliedUpdate));

        var result = applier.RollbackLast();

        Assert.IsTrue(result.RolledBack, result.Detail);
        Assert.AreEqual("current", File.ReadAllText(Path.Combine(data, "config.json")));
        Assert.AreEqual("keep", File.ReadAllText(Path.Combine(data, "notes.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(_install, "app.txt")));
    }

    private UpdatePackageApplier Create() =>
        new(_install, _updates, NullLogger.Instance);

    private string CreatePackage()
    {
        var package = Path.Combine(_updates, "incoming.pkg");
        using var zip = ZipFile.Open(package, ZipArchiveMode.Create);
        Write(zip, "app.txt", "new");
        Write(zip, "data/config.json", "package");
        Write(zip, "data/new.txt", "package");
        Write(zip, "models/secret.txt", "secret");
        Write(zip, "updates/nope.txt", "nope");
        return package;
    }

    private void WritePending(string package, string hash)
    {
        var pending = new PendingUpdate
        {
            Version = "9.9.9",
            PackagePath = package,
            Sha256 = hash,
            Bytes = new FileInfo(package).Length,
        };
        File.WriteAllText(
            Path.Combine(_updates, "pending.json"),
            JsonSerializer.Serialize(pending, PlatformJsonContext.Default.PendingUpdate));
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name);
        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }
}
