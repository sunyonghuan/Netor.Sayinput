using Netor.Sayinput.Infrastructure.Platform.Shell;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class SingleInstanceLockTests
{
    [TestMethod]
    public void MutexName_UsesMd5First12Chars_OfInstallDirectory()
    {
        var install = Path.Combine(Path.GetTempPath(), "sayinput-install-" + Guid.NewGuid().ToString("N"));

        var first = new SingleInstanceLock(install);
        var second = new SingleInstanceLock(install);

        Assert.AreEqual(first.MutexName, second.MutexName);
        Assert.IsTrue(first.MutexName.StartsWith("Sayinput.Backend.", StringComparison.Ordinal));
        Assert.AreEqual(12, first.MutexName["Sayinput.Backend.".Length..].Length);
    }

    [TestMethod]
    public void MutexName_DiffersByInstallDirectory()
    {
        var a = new SingleInstanceLock(Path.Combine(Path.GetTempPath(), "dir-a"));
        var b = new SingleInstanceLock(Path.Combine(Path.GetTempPath(), "dir-b"));

        Assert.AreNotEqual(a.MutexName, b.MutexName);
    }

    [TestMethod]
    public void TryAcquire_FirstInstance_ReturnsTrue()
    {
        var install = Path.Combine(Path.GetTempPath(), "sayinput-install-" + Guid.NewGuid().ToString("N"));
        var guard = new SingleInstanceLock(install);

        Assert.IsTrue(guard.TryAcquire());
        Assert.IsTrue(guard.IsAcquired);
    }

    [TestMethod]
    public void TryAcquire_SecondInstance_ReturnsFalse()
    {
        var install = Path.Combine(Path.GetTempPath(), "sayinput-install-" + Guid.NewGuid().ToString("N"));
        var first = new SingleInstanceLock(install);
        Assert.IsTrue(first.TryAcquire());

        var second = new SingleInstanceLock(install);
        Assert.IsFalse(second.TryAcquire());
        Assert.IsFalse(second.IsAcquired);
    }
}
