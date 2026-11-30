using System.Text;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Hotwords;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 设置页直接编辑热词所依赖的读写口。
/// 重点：相对路径必须写用户数据目录（安装目录可能只读），且保存不能丢注释与候选池。
/// </summary>
[TestClass]
public sealed class StaticTermStoreTests
{
    private string _root = string.Empty;
    private string _install = string.Empty;
    private string _userData = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "sayinput-terms-" + Guid.NewGuid().ToString("N"));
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
    public async Task Read_Relative_PrefersUserDataCopy()
    {
        File.WriteAllText(Path.Combine(_install, "terms.txt"), "安装词\n");
        File.WriteAllText(Path.Combine(_userData, "terms.txt"), "# 注释\n用户词\n");
        var store = Create("terms.txt");

        var document = await store.ReadAsync(CancellationToken.None);

        Assert.IsTrue(document.Exists);
        Assert.AreEqual("用户词", document.EditorText);
        Assert.AreEqual(1, document.TermCount);
        Assert.AreEqual(Path.Combine(_userData, "terms.txt"), document.Path);
    }

    [TestMethod]
    public async Task Read_Relative_FallsBackToInstallWhenUserCopyMissing()
    {
        File.WriteAllText(Path.Combine(_install, "terms.txt"), "甲\n乙\n");
        var store = Create("terms.txt");

        var document = await store.ReadAsync(CancellationToken.None);

        Assert.AreEqual("甲\n乙", document.EditorText);
        Assert.AreEqual(Path.Combine(_install, "terms.txt"), document.Path);
    }

    [TestMethod]
    public async Task Read_MissingFile_ReportsTargetPathAndEmptyText()
    {
        var store = Create("terms.txt");

        var document = await store.ReadAsync(CancellationToken.None);

        Assert.IsFalse(document.Exists);
        Assert.AreEqual("", document.EditorText);
        Assert.AreEqual(Path.Combine(_userData, "terms.txt"), document.Path);
    }

    [TestMethod]
    public async Task Read_BlankPath_ReturnsEmptyDocumentWithoutThrowing()
    {
        var store = Create("   ");

        var document = await store.ReadAsync(CancellationToken.None);

        Assert.IsFalse(document.Exists);
        Assert.AreEqual("", document.Path);
    }

    [TestMethod]
    public async Task Save_RelativePath_WritesUserDataNotInstall()
    {
        File.WriteAllText(Path.Combine(_install, "terms.txt"), "安装词\n");
        var store = Create("terms.txt");

        var result = await store.SaveAsync("甲\n乙", CancellationToken.None);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.AreEqual(2, result.TermCount);
        var written = Path.Combine(_userData, "terms.txt");
        StringAssert.Contains(File.ReadAllText(written), "甲");
        // 安装目录不能被改动。
        Assert.AreEqual("安装词\n", File.ReadAllText(Path.Combine(_install, "terms.txt")));
    }

    [TestMethod]
    public async Task Save_PreservesExistingCommentsAndCandidatePool()
    {
        var path = Path.Combine(_userData, "terms.txt");
        File.WriteAllText(path, "# 头注释\n旧词\n\n# ---- 候选池 ----\n# 新词\n");
        var store = Create("terms.txt");

        await store.SaveAsync("旧词\n加进来的词", CancellationToken.None);

        var content = File.ReadAllText(path);
        StringAssert.Contains(content, "# 头注释");
        StringAssert.Contains(content, "# ---- 候选池 ----");
        StringAssert.Contains(content, "# 新词");
        CollectionAssert.AreEqual(new[] { "旧词", "加进来的词" }, StaticTermFile.Parse(content).ToArray());
    }

    [TestMethod]
    public async Task Save_OverMaxTerms_ReturnsWarningButStillWrites()
    {
        var options = new AppOptions { Hotwords = new HotwordOptions { StaticFile = "terms.txt", StaticMaxTerms = 2 } };
        var store = new StaticTermStore(new MemorySettings(options), new PathResolver(_install, _userData));

        var result = await store.SaveAsync("甲\n乙\n丙", CancellationToken.None);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.IsNotNull(result.Warning);
        StringAssert.Contains(result.Warning!, "只有前 2 个");
        Assert.AreEqual(3, result.TermCount);
    }

    [TestMethod]
    public async Task Save_WithinMaxTerms_HasNoWarning()
    {
        var store = Create("terms.txt");

        var result = await store.SaveAsync("甲\n乙", CancellationToken.None);

        Assert.IsNull(result.Warning);
    }

    [TestMethod]
    public async Task Save_BlankPath_ReturnsError()
    {
        var store = Create("  ");

        var result = await store.SaveAsync("甲", CancellationToken.None);

        Assert.IsFalse(result.Succeeded);
        Assert.IsNotNull(result.Error);
    }

    [TestMethod]
    public async Task Save_CreatesMissingParentDirectory()
    {
        var nested = Path.Combine(_userData, "nested", "terms.txt");
        var store = Create(nested);

        var result = await store.SaveAsync("甲", CancellationToken.None);

        Assert.IsTrue(result.Succeeded, result.Error);
        Assert.IsTrue(File.Exists(nested));
    }

    [TestMethod]
    public async Task Save_ThenRead_RoundTripsTerms()
    {
        var store = Create("terms.txt");

        await store.SaveAsync("幂等, 灰度\n反序列化", CancellationToken.None);
        var document = await store.ReadAsync(CancellationToken.None);

        Assert.AreEqual("幂等\n灰度\n反序列化", document.EditorText);
        Assert.AreEqual(3, document.TermCount);
    }

    [TestMethod]
    public async Task Save_WritesUtf8WithoutBom()
    {
        var store = Create("terms.txt");

        await store.SaveAsync("幂等", CancellationToken.None);

        var bytes = File.ReadAllBytes(Path.Combine(_userData, "terms.txt"));
        Assert.AreNotEqual(0xEF, bytes[0]);
        Assert.AreEqual("幂等", StaticTermFile.Parse(Encoding.UTF8.GetString(bytes)).Single());
    }

    private StaticTermStore Create(string staticFile) =>
        new(new MemorySettings(new AppOptions { Hotwords = new HotwordOptions { StaticFile = staticFile } }),
            new PathResolver(_install, _userData));

    private sealed class MemorySettings(AppOptions current) : IAppSettings
    {
        public AppOptions Current { get; private set; } = current;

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
