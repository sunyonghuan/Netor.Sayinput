using Netor.Sayinput.Infrastructure.Platform.Shell;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class CrashRecoveryTests
{
    private string _logs = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _logs = Path.Combine(Path.GetTempPath(), "sayinput-crash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_logs);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_logs))
        {
            Directory.Delete(_logs, recursive: true);
        }
    }

    [TestMethod]
    public void TryWriteMarker_ThenDetectPendingCrash_ReturnsInfo()
    {
        var recovery = new CrashRecovery(_logs);
        var dump = Path.Combine(_logs, "crash-20260101-120000.dmp");

        Assert.IsTrue(recovery.TryWriteMarker(dump, out _));

        Assert.IsTrue(recovery.TryDetectPendingCrash(out var info));
        Assert.IsNotNull(info);
        Assert.AreEqual(dump, info.DumpPath);
        Assert.AreEqual(_logs, info.LogDirectory);
    }

    [TestMethod]
    public void TryDetectPendingCrash_NoMarker_ReturnsFalse()
    {
        var recovery = new CrashRecovery(_logs);

        Assert.IsFalse(recovery.TryDetectPendingCrash(out var info));
        Assert.IsNull(info);
    }

    [TestMethod]
    public void Acknowledge_RemovesMarker()
    {
        var recovery = new CrashRecovery(_logs);
        recovery.TryWriteMarker(Path.Combine(_logs, "crash-x.dmp"), out _);

        recovery.Acknowledge();

        Assert.IsFalse(File.Exists(recovery.MarkerPath));
    }

    [TestMethod]
    public void CleanupDumps_KeepsOnlyLatestThree()
    {
        var recovery = new CrashRecovery(_logs);
        foreach (var name in new[]
        {
            "crash-20260101-010000.dmp",
            "crash-20260101-020000.dmp",
            "crash-20260101-030000.dmp",
            "crash-20260101-040000.dmp",
            "crash-20260101-050000.dmp",
        })
        {
            File.WriteAllText(Path.Combine(_logs, name), "x");
        }

        recovery.CleanupDumps();

        var remaining = Directory.GetFiles(_logs, "crash-*.dmp").Select(Path.GetFileName).OrderBy(n => n).ToArray();
        CollectionAssert.AreEqual(
            new[]
            {
                "crash-20260101-030000.dmp",
                "crash-20260101-040000.dmp",
                "crash-20260101-050000.dmp",
            },
            remaining);
    }
}
