using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 校验 <c>res/presets/*.json</c> 本身能按真实序列化约定解析。
/// <para>
/// 发布脚本只做文件复制，字段名写错（例如 python 风格的下划线键）不会有任何报错：
/// 反序列化忽略未知键，运行时得到的是一份「看起来有值、实际全是默认」的种子，
/// 线上卷首启又会回到进程内推理。所以这里直接读仓库里的那两个文件。
/// </para>
/// </summary>
[TestClass]
public sealed class EditionPresetTests
{
    private static string? FindPresetDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "res", "presets");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static EditionProfile Load(string fileName)
    {
        var root = FindPresetDirectory();
        if (root is null)
        {
            Assert.Inconclusive("找不到 res/presets，测试工程不在仓库内运行。");
        }

        // 预设文件名与运行时文件名不同，复制成 edition.json 再读，走的就是发布包里的同一条路径。
        var install = Path.Combine(Path.GetTempPath(), "sayinput-preset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(install);
        try
        {
            File.Copy(Path.Combine(root, fileName), Path.Combine(install, EditionProfileReader.FileName));
            return new EditionProfileReader(install, NullLogger<EditionProfileReader>.Instance).Read();
        }
        finally
        {
            Directory.Delete(install, recursive: true);
        }
    }

    [TestMethod]
    public void LocalPreset_ShouldParseAsInProcessAndLocalPolish()
    {
        var profile = Load("edition-local.json");

        Assert.AreEqual(EditionNames.Local, profile.NormalizedEdition);
        Assert.AreEqual("本地版", profile.DisplayName);
        Assert.AreEqual(AsrEngineKind.InProcess, profile.Options.Asr.Engine);
        Assert.AreEqual(PolishEngineKind.Local, profile.Options.Polish.Engine);
        Assert.AreEqual(string.Empty, profile.Options.Provider.ActiveFor(ProviderSlot.Asr));
    }

    [TestMethod]
    public void OnlinePreset_ShouldParseAsProviderAndOnlinePolish()
    {
        var profile = Load("edition-online.json");

        Assert.AreEqual(EditionNames.Online, profile.NormalizedEdition);
        Assert.AreEqual("线上版", profile.DisplayName);
        Assert.AreEqual(AsrEngineKind.Provider, profile.Options.Asr.Engine);
        Assert.AreEqual(PolishEngineKind.Online, profile.Options.Polish.Engine);
        Assert.AreEqual("qianwen-asr", profile.Options.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.AreEqual("qianwen-asr", profile.Options.Provider.ActiveFor(ProviderSlot.Asr));
        Assert.IsFalse(profile.Options.Asr.AllowLocalFallback, "线上卷不该为兜底白占显存");
        // 种子只写三段，其余段必须由默认值补齐：缺 paths 会让组合根解析日志目录时空引用，
        // 程序在写第一条日志之前就退出（实测过）。
        Assert.IsNotNull(profile.Options.Paths, "线上种子必须补齐 paths");
        Assert.IsNotNull(profile.Options.Audio, "线上种子必须补齐 audio");
        Assert.AreEqual(2, profile.Options.SchemaVersion, "缺 schemaVersion 会被当成旧配置去迁移");
    }

    [TestMethod]
    public void OnlinePreset_ShouldNotShipCredentials()
    {
        // 预设里写死 Key 会随每个包一起分发，且写进了安装目录。必须是空串，由用户自己填。
        var options = Load("edition-online.json").Options;

        Assert.AreEqual(string.Empty, options.Polish.OnlineBaseUrl, "线上版不能预置 Base URL");
        Assert.AreEqual(string.Empty, options.Polish.OnlineApiKey, "线上版不能预置 API Key");
    }
}
