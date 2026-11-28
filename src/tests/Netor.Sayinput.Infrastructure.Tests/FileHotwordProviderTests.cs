using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Hotwords;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class FileHotwordProviderTests
{
    private string _root = string.Empty;
    private string _install = string.Empty;
    private string _userData = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "sayinput-hotword-" + Guid.NewGuid().ToString("N"));
        _install = Path.Combine(_root, "install");
        _userData = Path.Combine(_root, "userdata");
        Directory.CreateDirectory(_install);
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
    public void Capture_Relative_PrefersUserDataOverInstall()
    {
        File.WriteAllText(Path.Combine(_install, "terms.txt"), "安装词\n");
        File.WriteAllText(Path.Combine(_userData, "terms.txt"), "# 注释\n\n  用户词  \n");
        var provider = Create("terms.txt");

        var actual = provider.Capture().StaticTerms;

        CollectionAssert.AreEqual(new[] { "用户词" }, actual.ToArray());
    }

    [TestMethod]
    public void Capture_Relative_FallsBackToInstallWhenUserCopyMissing()
    {
        File.WriteAllText(Path.Combine(_install, "terms.txt"), "甲\n#跳过\n乙\n");
        var provider = Create("terms.txt");

        var actual = provider.Capture().StaticTerms;

        CollectionAssert.AreEqual(new[] { "甲", "乙" }, actual.ToArray());
    }

    [TestMethod]
    public void Capture_AbsolutePath_DoesNotUseInstallOrUserCopy()
    {
        var picked = Path.Combine(_root, "picked.txt");
        File.WriteAllText(Path.Combine(_install, "terms.txt"), "安装词");
        File.WriteAllText(Path.Combine(_userData, "terms.txt"), "用户词");
        File.WriteAllText(picked, "选定词\n");
        var provider = Create(picked);

        var actual = provider.Capture().StaticTerms;

        CollectionAssert.AreEqual(new[] { "选定词" }, actual.ToArray());
    }

    [TestMethod]
    public void Capture_MissingOrBlank_ReturnsEmpty()
    {
        var missing = Create("missing.txt");
        var blank = Create("   ");

        Assert.AreEqual(0, missing.Capture().StaticTerms.Count);
        Assert.AreEqual(0, blank.Capture().StaticTerms.Count);
    }

    [TestMethod]
    public void Capture_SettingsChange_ReadsTheNewFile()
    {
        File.WriteAllText(Path.Combine(_userData, "one.txt"), "甲");
        File.WriteAllText(Path.Combine(_userData, "two.txt"), "乙");
        var settings = new MemorySettings(Options("one.txt"));
        var provider = Create(settings);

        Assert.AreEqual("甲", provider.Capture().StaticTerms[0]);
        settings.Update(Options("two.txt"));
        Assert.AreEqual("乙", provider.Capture().StaticTerms[0]);
    }

    [TestMethod]
    public void Capture_FileChanged_Rereads()
    {
        var path = Path.Combine(_userData, "terms.txt");
        File.WriteAllText(path, "甲\n");
        var provider = Create("terms.txt");
        Assert.AreEqual("甲", provider.Capture().StaticTerms[0]);

        File.WriteAllText(path, "乙\n丙\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        CollectionAssert.AreEqual(new[] { "乙", "丙" }, provider.Capture().StaticTerms.ToArray());
    }

    [TestMethod]
    public void Capture_UnreadableFile_ReturnsEmpty()
    {
        var path = Path.Combine(_userData, "locked.txt");
        File.WriteAllText(path, "甲\n");
        var provider = Create(path);
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        var actual = provider.Capture().StaticTerms;

        Assert.AreEqual(0, actual.Count);
    }

    [TestMethod]
    public async Task GetBiasTerms_IncludesStaticWithinShare()
    {
        File.WriteAllText(Path.Combine(_userData, "terms.txt"), "甲\n乙\n丙\n");
        var provider = Create(new AppOptions
        {
            Hotwords = new HotwordOptions { StaticFile = "terms.txt", StaticMaxTerms = 2, BiasMaxTerms = 150 },
        });

        var actual = (await provider.GetBiasTermsAsync(CancellationToken.None)).ToArray();

        var firstStatic = Array.IndexOf(actual, "甲");
        Assert.IsTrue(firstStatic > Array.IndexOf(actual, "发送"));
        Assert.IsTrue(Array.IndexOf(actual, "乙") > firstStatic);
        Assert.IsFalse(actual.Contains("丙"));
    }

    private FileHotwordProvider Create(string staticFile) =>
        Create(Options(staticFile));

    private FileHotwordProvider Create(AppOptions options) =>
        Create(new MemorySettings(options));

    private FileHotwordProvider Create(MemorySettings settings) =>
        new(settings, new PathResolver(_install, _userData), new BiasComposer());

    private static AppOptions Options(string staticFile) =>
        new() { Hotwords = new HotwordOptions { StaticFile = staticFile } };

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
