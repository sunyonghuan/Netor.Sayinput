using Microsoft.Extensions.Logging;
using Netor.Sayinput.Infrastructure.Logging;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class FileLoggerTests
{
    private string _directory = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sayinput-log-" + Guid.NewGuid().ToString("N"));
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

    private FileLogger CreateLogger(FileLoggerOptions? options = null) =>
        new("Sayinput.Tests", options ?? new FileLoggerOptions { LogDirectory = _directory }, new object());

    [TestMethod]
    public void Log_Information_ShouldWriteLineWithLevelAndCategory()
    {
        var logger = CreateLogger();

        logger.LogInformation("hello {name}", "world");

        var files = Directory.GetFiles(_directory, "app-*.log");
        Assert.AreEqual(1, files.Length);

        var line = File.ReadAllText(files[0]);
        StringAssert.Contains(line, "[INFO");
        StringAssert.Contains(line, "[Sayinput.Tests]");
        StringAssert.Contains(line, "hello world");
    }

    [TestMethod]
    public void Log_TranscriptByDefault_ShouldBeFiltered()
    {
        var logger = CreateLogger();

        logger.LogInformation("转写结果 {transcript}", "敏感正文");

        var files = Directory.GetFiles(_directory, "app-*.log");
        Assert.AreEqual(0, files.Length, "默认 LogTranscripts=false，含 transcript 的日志不得落盘");
    }

    [TestMethod]
    public void Log_TranscriptAtDebug_WhenEnabled_ShouldBeWritten()
    {
        var logger = CreateLogger(new FileLoggerOptions { LogDirectory = _directory, LogTranscripts = true });

        logger.LogDebug("转写结果 {transcript}", "敏感正文");

        var files = Directory.GetFiles(_directory, "app-*.log");
        Assert.AreEqual(1, files.Length);
        StringAssert.Contains(File.ReadAllText(files[0]), "敏感正文");
    }

    [TestMethod]
    public void Log_TranscriptAtInfo_EvenWhenEnabled_ShouldBeFiltered()
    {
        var logger = CreateLogger(new FileLoggerOptions { LogDirectory = _directory, LogTranscripts = true });

        logger.LogInformation("转写结果 {transcript}", "敏感正文");

        var files = Directory.GetFiles(_directory, "app-*.log");
        Assert.AreEqual(0, files.Length, "Information 及以上永不记录正文（07 §6.4）");
    }

    [TestMethod]
    public void Log_ShouldCleanupOutdatedFiles()
    {
        var old = Path.Combine(_directory, "app-2020-01-01.log");
        File.WriteAllText(old, "old");

        var logger = CreateLogger(new FileLoggerOptions { LogDirectory = _directory, RetainDays = 14 });
        logger.LogInformation("now");

        Assert.IsFalse(File.Exists(old), "超出 14 天的日志应被清理");
    }
}
