using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class DirectoryInitializerTests
{
    private string _install = string.Empty;
    private string _userData = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        var root = Path.Combine(Path.GetTempPath(), "sayinput-dirinit-" + Guid.NewGuid().ToString("N"));
        _install = Path.Combine(root, "install");
        _userData = Path.Combine(root, "userdata");
        Directory.CreateDirectory(_install);
    }

    [TestCleanup]
    public void Cleanup()
    {
        var root = Path.GetDirectoryName(_userData);
        if (root is not null && Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void EnsureInitialized_ShouldCreateSubDirectories()
    {
        var initializer = new DirectoryInitializer(_install, _userData, NullLogger<DirectoryInitializer>.Instance);

        initializer.EnsureInitialized();

        foreach (var sub in new[] { "logs", "history", "audio", "tts-cache", "updates", "providers" })
        {
            Assert.IsTrue(Directory.Exists(Path.Combine(_userData, sub)), $"{sub} 目录应被创建");
        }
    }

    [TestMethod]
    public void EnsureInitialized_ShouldCopyTermsFromInstallWhenMissing()
    {
        File.WriteAllText(Path.Combine(_install, "terms.txt"), "术语1\n术语2");
        var initializer = new DirectoryInitializer(_install, _userData, NullLogger<DirectoryInitializer>.Instance);

        initializer.EnsureInitialized();

        var target = Path.Combine(_userData, "terms.txt");
        Assert.IsTrue(File.Exists(target));
        Assert.AreEqual("术语1\n术语2", File.ReadAllText(target));
    }

    [TestMethod]
    public void EnsureInitialized_ShouldNotOverwriteExistingTerms()
    {
        File.WriteAllText(Path.Combine(_install, "terms.txt"), "默认");
        Directory.CreateDirectory(_userData);
        File.WriteAllText(Path.Combine(_userData, "terms.txt"), "用户自定");
        var initializer = new DirectoryInitializer(_install, _userData, NullLogger<DirectoryInitializer>.Instance);

        initializer.EnsureInitialized();

        Assert.AreEqual("用户自定", File.ReadAllText(Path.Combine(_userData, "terms.txt")));
    }

    [TestMethod]
    public void EnsureInitialized_ShouldBeIdempotent()
    {
        var initializer = new DirectoryInitializer(_install, _userData, NullLogger<DirectoryInitializer>.Instance);

        initializer.EnsureInitialized();
        initializer.EnsureInitialized();

        Assert.IsTrue(Directory.Exists(_userData));
    }

    [TestMethod]
    public void EnsureInitialized_ShouldExposeWritableDataDirectory()
    {
        var initializer = new DirectoryInitializer(_install, _userData, NullLogger<DirectoryInitializer>.Instance);

        initializer.EnsureInitialized();

        Assert.IsTrue(initializer.IsWritable);
        Assert.IsFalse(File.Exists(Path.Combine(_userData, ".write-probe")));
    }
}
