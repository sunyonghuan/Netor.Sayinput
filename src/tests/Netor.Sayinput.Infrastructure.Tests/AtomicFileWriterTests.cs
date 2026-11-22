using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class AtomicFileWriterTests
{
    private string _directory = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sayinput-atomic-" + Guid.NewGuid().ToString("N"));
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

    [TestMethod]
    public void WriteAllText_ShouldCreateFileUtf8NoBom()
    {
        var path = Path.Combine(_directory, "config.json");

        AtomicFileWriter.WriteAllText(path, "{\"a\":1}");

        var bytes = File.ReadAllBytes(path);
        Assert.IsTrue(bytes.Length > 0);
        // UTF-8 无 BOM：开头不应是 EF BB BF。
        Assert.IsFalse(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.AreEqual("{\"a\":1}", File.ReadAllText(path));
    }

    [TestMethod]
    public void WriteAllText_Overwrite_ShouldKeepSingleBackup()
    {
        var path = Path.Combine(_directory, "config.json");

        AtomicFileWriter.WriteAllText(path, "v1");
        AtomicFileWriter.WriteAllText(path, "v2");

        Assert.AreEqual("v2", File.ReadAllText(path));
        Assert.AreEqual("v1", File.ReadAllText(path + ".bak"));
        Assert.IsFalse(File.Exists(path + ".tmp"));
    }

    [TestMethod]
    public async Task WriteAllTextAsync_ShouldWriteContent()
    {
        var path = Path.Combine(_directory, "config.json");

        await AtomicFileWriter.WriteAllTextAsync(path, "async-content");

        Assert.AreEqual("async-content", await File.ReadAllTextAsync(path));
    }

    [TestMethod]
    public void WriteAllText_ShouldCreateParentDirectory()
    {
        var path = Path.Combine(_directory, "nested", "sub", "config.json");

        AtomicFileWriter.WriteAllText(path, "x");

        Assert.IsTrue(File.Exists(path));
    }
}
