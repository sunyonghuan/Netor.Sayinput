using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class EditionProfileReaderTests
{
    private string _install = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _install = Path.Combine(Path.GetTempPath(), "sayinput-edition-" + Guid.NewGuid().ToString("N"));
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

    private string WriteEdition(string json)
    {
        var path = Path.Combine(_install, EditionProfileReader.FileName);
        File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private EditionProfile Read() =>
        new EditionProfileReader(_install, NullLogger<EditionProfileReader>.Instance).Read();

    [TestMethod]
    public void Read_MissingFile_ShouldBehaveAsLocal()
    {
        // 开发期 dotnet run 就是这种情况：没有 edition.json。
        var profile = Read();

        Assert.AreEqual(EditionNames.Local, profile.NormalizedEdition);
        Assert.AreEqual(AsrEngineKind.InProcess, profile.Options.Asr.Engine);
        Assert.AreEqual(PolishEngineKind.Local, profile.Options.Polish.Engine);
    }

    [TestMethod]
    public void Read_OnlinePreset_ShouldReturnProviderAndOnlinePolish()
    {
        WriteEdition("""
            {
              "edition": "online",
              "displayName": "线上版",
              "options": {
                "asr": { "engine": "Provider", "allowLocalFallback": false },
                "polish": { "engine": "Online" }
              }
            }
            """);

        var profile = Read();

        Assert.AreEqual(EditionNames.Online, profile.NormalizedEdition);
        Assert.AreEqual(AsrEngineKind.Provider, profile.Options.Asr.Engine);
        Assert.AreEqual(PolishEngineKind.Online, profile.Options.Polish.Engine);
        Assert.IsFalse(profile.Options.Asr.AllowLocalFallback);
    }

    [TestMethod]
    public void Read_InvalidJson_ShouldFallBackToLocalWithoutThrowing()
    {
        // 发行版标识只影响首启默认值，不该因为它让程序起不来。
        WriteEdition("{ not json ");

        var profile = Read();

        Assert.AreEqual(EditionNames.Local, profile.NormalizedEdition);
    }

    [TestMethod]
    public void Read_UnknownEdition_ShouldNormalizeToLocal()
    {
        WriteEdition("""{ "edition": "ultra" }""");

        Assert.AreEqual(EditionNames.Local, Read().NormalizedEdition);
    }

    [TestMethod]
    public void Read_MissingOptions_ShouldNotReturnNull()
    {
        // 只有 edition、没有 options：序列化上下文会把缺失对象填成默认值，
        // 不能返回 null 让下游构造 JsonAppSettings 时炸空引用。
        WriteEdition("""{ "edition": "online" }""");

        var profile = Read();

        Assert.IsNotNull(profile.Options);
        Assert.IsNotNull(profile.Options.Asr);
        Assert.AreEqual(EditionNames.Online, profile.NormalizedEdition);
    }

    [TestMethod]
    public void FilePath_ShouldPointIntoInstallDirectory()
    {
        var path = new EditionProfileReader(_install).FilePath;

        Assert.AreEqual(Path.Combine(Path.GetFullPath(_install), "edition.json"), path);
    }
}
