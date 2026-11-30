using System.Text.RegularExpressions;

namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// 应用名与图标接入约定。产品对外名是 <c>Sayinput</c>（可执行体 Sayinput.exe / Sayinput），
/// 程序集名从 Desktop 工程读取，避免「改名只改一半」。
/// </summary>
[TestClass]
public sealed class AppPackagingTests
{
    private static readonly string DesktopCsproj =
        Path.Combine(RepoLayout.DesktopProject, "Netor.Sayinput.Desktop.csproj");

    [TestMethod]
    public void DesktopAssemblyName_IsProductName()
    {
        Assert.AreEqual(
            "Sayinput",
            RepoLayout.DesktopAssemblyName,
            "Desktop 的 AssemblyName 必须是 Sayinput，发布产物才是 Sayinput.exe / Sayinput。");
    }

    [TestMethod]
    public void Icon_IsWiredIntoBuild()
    {
        var text = File.ReadAllText(DesktopCsproj);

        Assert.IsTrue(
            Regex.IsMatch(text, "<ApplicationIcon\\s+Condition=[^>]*>"),
            "csproj 缺少带条件的 ApplicationIcon（Windows PE 图标）。");

        Assert.IsTrue(
            Regex.IsMatch(text, "<AvaloniaResource[^>]*_AppIconPngPath[^>]*>"),
            "csproj 未把窗口图标声明为 AvaloniaResource。");

        Assert.IsTrue(
            Regex.IsMatch(text, "<Link>\\s*Assets\\\\app\\.png\\s*</Link>"),
            "窗口图标的 avares 逻辑路径必须是 Assets\\app.png，否则 AppIcon 取不到资源。");
    }

    [TestMethod]
    public void Icon_FilesAreCommitted()
    {
        var iconDir = Path.Combine(RepoLayout.ResDirectory, "icons");
        // ico = Windows PE 资源，png = 三平台窗口图标，icns = macOS .app bundle。
        foreach (var name in new[] { "app.png", "app.ico", "app.icns" })
        {
            var path = Path.Combine(iconDir, name);
            Assert.IsTrue(File.Exists(path), $"缺少 {Path.Combine("res", "icons", name)}");
        }

        // PNG 魔数：防止把占位文本当成图标提交。
        var png = File.ReadAllBytes(Path.Combine(iconDir, "app.png"));
        CollectionAssert.AreEqual(
            new byte[] { 0x89, 0x50, 0x4E, 0x47 },
            png[..4],
            "res/icons/app.png 不是 PNG。");

        // ICNS 魔数：与 PNG / ICO 区分，防止误把 png 改后缀交上来。
        var icns = File.ReadAllBytes(Path.Combine(iconDir, "app.icns"));
        CollectionAssert.AreEqual(
            new byte[] { 0x69, 0x63, 0x6E, 0x73 },
            icns[..4],
            "res/icons/app.icns 不是 ICNS。");
    }

    [TestMethod]
    public void ReleaseScript_ReadsAssemblyName()
    {
        var script = Path.Combine(RepoLayout.RootDirectory, "scripts", "release.ps1");
        var text = File.ReadAllText(script);

        Assert.IsFalse(
            text.Contains("Netor.Sayinput.Desktop.exe", StringComparison.Ordinal),
            "release.ps1 仍写死了旧可执行体名，应从工程文件读取 AssemblyName。");

        Assert.IsTrue(
            text.Contains("<AssemblyName>", StringComparison.Ordinal),
            "release.ps1 未读取 AssemblyName。");
    }
}
