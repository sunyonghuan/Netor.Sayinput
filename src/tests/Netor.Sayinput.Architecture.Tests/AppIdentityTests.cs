using System.Buffers.Binary;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// 品牌一致性约定：产品名、窗口标题、应用图标三者必须指向同一套资产。
///
/// 目标不是「测试图标好看」，而是锁住三件容易只改一半的事：
/// 1. 窗口标题全部以产品名开头（任务栏 / Alt+Tab 能认出是同一个程序）；
/// 2. 每个窗口的 Title 都来自 <c>Shell/WindowTitles.cs</c>，不在 XAML 里散写中文；
/// 3. 胶囊与托盘的现画图形使用品牌几何 <c>Shell/BrandGlyph.cs</c>，不退回到通用麦克风符号。
/// </summary>
[TestClass]
public sealed class AppIdentityTests
{
    private static readonly string DesktopProject = RepoLayout.DesktopProject;

    [TestMethod]
    public void WindowTitles_AreProductBranded()
    {
        var product = ReadProductName();
        var titles = typeof(Netor.Sayinput.Desktop.Shell.WindowTitles)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToArray();

        Assert.IsTrue(titles.Length >= 6, "WindowTitles 至少应覆盖主窗口、胶囊、面板、确认、运行环境、首启引导。");

        var offenders = titles
            .Select(f => (f.Name, Value: (string)f.GetRawConstantValue()!))
            .Where(t => !t.Value.StartsWith(product, StringComparison.Ordinal))
            .Select(t => $"{t.Name}={t.Value}")
            .ToArray();

        Assert.AreEqual(
            0,
            offenders.Length,
            $"以下窗口标题未以产品名 {product} 开头：" + string.Join(", ", offenders));
    }

    [TestMethod]
    public void EveryWindowTitle_ComesFromWindowTitles()
    {
        var windows = WindowXamlFiles().ToArray();
        Assert.IsTrue(windows.Length >= 6, "未扫描到全部窗口 XAML。");

        var missing = windows
            .Where(f => !Regex.IsMatch(File.ReadAllText(f), @"Title=""\{x:Static shell:WindowTitles\."))
            .ToArray();

        Assert.AreEqual(
            0,
            missing.Length,
            "以下窗口的 Title 未引用 Shell:WindowTitles（禁止在 XAML 里散写标题）：" +
            string.Join(", ", missing.Select(Path.GetFileName)));
    }

    [TestMethod]
    public void CapsuleAndTray_DrawBrandGlyph()
    {
        var capsule = Path.Combine(DesktopProject, "Controls", "CapsuleControl.cs");
        var tray = Path.Combine(DesktopProject, "Shell", "TrayGlyph.cs");

        foreach (var file in new[] { capsule, tray })
        {
            var text = File.ReadAllText(file);
            Assert.IsTrue(
                text.Contains("BrandGlyph", StringComparison.Ordinal),
                $"{Path.GetFileName(file)} 未使用品牌图形 BrandGlyph。");
        }
    }

    [TestMethod]
    public void ShippedIcon_IsMultiSizeAndFullResolution()
    {
        var iconDir = Path.Combine(RepoLayout.ResDirectory, "icons");
        var ico = File.ReadAllBytes(Path.Combine(iconDir, "app.ico"));

        // ICONDIR: reserved(2) + type(2) + count(2)，小端。
        Assert.AreEqual((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(0, 2)), "app.ico 不是图标文件。");
        var count = BinaryPrimitives.ReadUInt16LittleEndian(ico.AsSpan(4, 2));
        Assert.IsTrue(count >= 5, $"app.ico 只含 {count} 个尺寸，任务栏与资源管理器会发虚。");

        var png = File.ReadAllBytes(Path.Combine(iconDir, "app.png"));
        var width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        Assert.AreEqual(1024u, width, "app.png 宽度必须是 1024（窗口图标按位图缩放，源图过小会糊）。");
        Assert.AreEqual(1024u, height, "app.png 高度必须是 1024。");
    }

    /// <summary>产品名从 WindowTitles.Product 取真值，改名时只改一处也能被测试发现。</summary>
    private static string ReadProductName() =>
        typeof(Netor.Sayinput.Desktop.Shell.WindowTitles)
            .GetField(nameof(Netor.Sayinput.Desktop.Shell.WindowTitles.Product))!
            .GetRawConstantValue() as string
        ?? throw new AssertFailedException("WindowTitles.Product 缺失。");

    /// <summary>枚举根元素为 Window / ArcWindow 的 XAML。UserControl 与样式文件不参与。</summary>
    private static IEnumerable<string> WindowXamlFiles()
    {
        var sep = Path.DirectorySeparatorChar;
        var bin = $"{sep}bin{sep}";
        var obj = $"{sep}obj{sep}";

        return Directory
            .EnumerateFiles(DesktopProject, "*.axaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains(bin, StringComparison.Ordinal))
            .Where(f => !f.Contains(obj, StringComparison.Ordinal))
            .Where(f =>
            {
                var root = File.ReadLines(f).FirstOrDefault() ?? string.Empty;
                return root.StartsWith("<Window", StringComparison.Ordinal)
                    || root.StartsWith("<arc:ArcWindow", StringComparison.Ordinal);
            });
    }
}
