using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Tests;

[TestClass]
public sealed class LocalRuntimeCatalogTests
{
    private string _install = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _install = Path.Combine(Path.GetTempPath(), "sayinput-runtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_install);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_install))
        {
            Directory.Delete(_install, recursive: true);
        }
    }

    private void CreateLibrary(string relativePath)
    {
        var full = Path.Combine(_install, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, [0]);
    }

    [TestMethod]
    public void HasLocalInference_NoRuntimesDirectory_ShouldBeFalse()
    {
        // 线上卷就是这样：整个 runtimes/ 不进包。
        Assert.IsFalse(LocalRuntimeCatalog.HasLocalInference(_install, "win-x64"));
    }

    [TestMethod]
    public void HasLocalInference_WindowsBackendSubdirectory_ShouldBeTrue()
    {
        // Windows 把各后端放在 native/<backend>/ 下。
        CreateLibrary("runtimes/win-x64/native/avx2/llama.dll");

        Assert.IsTrue(LocalRuntimeCatalog.HasLocalInference(_install, "win-x64"));
    }

    [TestMethod]
    public void HasLocalInference_MacFlattenedLayout_ShouldBeTrue()
    {
        // macOS 是平铺在 native/ 下，没有后端子目录。
        CreateLibrary("runtimes/osx-arm64/native/libllama.dylib");

        Assert.IsTrue(LocalRuntimeCatalog.HasLocalInference(_install, "osx-arm64"));
    }

    [TestMethod]
    public void HasLocalInference_OtherRidPresent_ShouldNotCount()
    {
        // 目录里只有别的 RID 的库，对当前安装等于没有：
        // 这种情况出现在用户手改过安装目录，不能让它误判为可本地推理。
        CreateLibrary("runtimes/linux-x64/native/avx2/libllama.so");

        Assert.IsFalse(LocalRuntimeCatalog.HasLocalInference(_install, "win-x64"));
    }

    [TestMethod]
    public void HasLocalInference_EmptyRid_ShouldUseCurrentProcessRid()
    {
        CreateLibrary($"runtimes/{LocalRuntimeCatalog.CurrentRid()}/native/avx2/llama.dll");
        CreateLibrary($"runtimes/{LocalRuntimeCatalog.CurrentRid()}/native/libllama.so");
        CreateLibrary($"runtimes/{LocalRuntimeCatalog.CurrentRid()}/native/libllama.dylib");

        Assert.IsTrue(LocalRuntimeCatalog.HasLocalInference(_install));
    }

    [TestMethod]
    public void MissingRuntimeMessage_ShouldNameEditionAndExit()
    {
        var online = LocalRuntimeCatalog.MissingRuntimeMessage(EditionNames.Online);
        var unknown = LocalRuntimeCatalog.MissingRuntimeMessage();

        StringAssert.Contains(online, "线上版");
        StringAssert.Contains(online, "语音供应商");
        StringAssert.Contains(unknown, "本次安装不含本地推理运行时");
    }
}
