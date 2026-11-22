using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Infrastructure.Platform.Shell;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class CrashHandlerTests
{
    private string _logs = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _logs = Path.Combine(Path.GetTempPath(), "sayinput-crashhandler-" + Guid.NewGuid().ToString("N"));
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
    public void HandleCrash_WritesDumpAndMarker_ThenExitsWithCode1()
    {
        var recovery = new CrashRecovery(_logs);
        int? exitCode = null;
        bool gracefulCalled = false;

        var handler = new CrashHandler(
            NullLogger<CrashHandler>.Instance,
            recovery,
            gracefulShutdown: () => gracefulCalled = true,
            gracefulTimeout: TimeSpan.FromSeconds(1),
            exit: code => exitCode = code);

        handler.HandleCrash(new InvalidOperationException("测试崩溃"));

        Assert.IsTrue(gracefulCalled);
        Assert.AreEqual(1, exitCode);
        Assert.IsTrue(Directory.GetFiles(_logs, "crash-*.dmp").Length >= 1);
        Assert.IsTrue(recovery.TryDetectPendingCrash(out var info));
        Assert.IsNotNull(info);
    }

    [TestMethod]
    public void HandleCrash_OnlyHandlesFirstTime()
    {
        var recovery = new CrashRecovery(_logs);
        int exitCount = 0;

        var handler = new CrashHandler(
            NullLogger<CrashHandler>.Instance,
            recovery,
            gracefulShutdown: static () => { },
            gracefulTimeout: TimeSpan.FromSeconds(1),
            exit: _ => exitCount++);

        handler.HandleCrash(new InvalidOperationException("第一次"));
        handler.HandleCrash(new InvalidOperationException("第二次"));

        Assert.AreEqual(1, exitCount);
    }

    [TestMethod]
    public void HandleCrash_OnShutdownTimeout_StillExits()
    {
        var recovery = new CrashRecovery(_logs);
        int? exitCode = null;

        var handler = new CrashHandler(
            NullLogger<CrashHandler>.Instance,
            recovery,
            gracefulShutdown: static () => Thread.Sleep(2000),
            gracefulTimeout: TimeSpan.FromMilliseconds(100),
            exit: code => exitCode = code);

        handler.HandleCrash(new InvalidOperationException("超时"));

        Assert.AreEqual(1, exitCode);
    }
}
