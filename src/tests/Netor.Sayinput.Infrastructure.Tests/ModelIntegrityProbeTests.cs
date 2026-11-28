using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Update;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class ModelIntegrityProbeTests
{
    private string _root = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "sayinput-probe-" + Guid.NewGuid().ToString("N"));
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
    public void Check_ShouldReportMissingAndUndersizedFilesWithoutManifest()
    {
        var install = Path.Combine(_root, "install");
        var user = Path.Combine(_root, "user");
        Directory.CreateDirectory(Path.Combine(install, "models"));
        File.WriteAllText(Path.Combine(install, "models", "asr.gguf"), "tiny");
        var probe = new ModelIntegrityProbe(install, user, NullLogger<ModelIntegrityProbe>.Instance);
        var options = new AppOptions
        {
            Asr = new AsrOptions { ModelPath = "models/asr.gguf", MmprojPath = "models/mmproj.gguf" },
            Polish = new PolishOptions { LoraDir = "polish_lora" },
        };

        var missing = probe.Check(options);

        Assert.IsTrue(missing.Any(item => item.Key == "asr" && item.Hint == "大小不符"));
        Assert.IsTrue(missing.Any(item => item.Key == "mmproj" && item.Hint == "文件不存在"));
        Assert.IsTrue(missing.Any(item => item.Key == "vad" && item.Hint == "文件不存在"));
        Assert.IsFalse(File.Exists(Path.Combine(user, "model-integrity-cache.json")));
    }
}
