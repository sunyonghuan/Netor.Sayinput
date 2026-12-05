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

    /// <summary>
    /// 品牌图形只在托盘与应用图标上出现，胶囊待机态用原型的话筒图标。
    /// <para>
    /// 原约束要求「胶囊 + 托盘都用 BrandGlyph」，用意是让常驻视觉同源。
    /// 但原型（<c>docs/界面原型/胶囊与面板动效.html</c>）的待机图标是 <c>#i-mic</c>：
    /// 一个标准话筒符号，不是品牌图形。按原型还原后，胶囊不再包含 BrandGlyph，
    /// 品牌识别由托盘、任务栏图标与主窗口标题保留。这里把断言改成不变量本身：
    /// 托盘必须画品牌图形，而胶囊不得再引用它（防止又改回品牌图形而与原型不一致）。
    /// </para>
    /// </summary>
    [TestMethod]
    public void Tray_DrawsBrandGlyph_AndCapsuleFollowsPrototype()
    {
        var tray = Path.Combine(DesktopProject, "Shell", "TrayGlyph.cs");
        Assert.IsTrue(
            File.ReadAllText(tray).Contains("BrandGlyph", StringComparison.Ordinal),
            "TrayGlyph.cs 未使用品牌图形 BrandGlyph。");

        // 胶囊的绘制在 partial 文件里，两个文件都要查。
        foreach (var name in new[] { "CapsuleControl.cs", "CapsuleControl.Render.cs" })
        {
            var capsule = Path.Combine(DesktopProject, "Controls", name);
            Assert.IsFalse(
                File.ReadAllText(capsule).Contains("BrandGlyph", StringComparison.Ordinal),
                $"{name} 又用回了品牌图形；原型待机图标是 #i-mic。");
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
