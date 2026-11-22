using System.Text.RegularExpressions;

namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// 源码卫生类架构测试（08 §2 AT-07、AT-10、AT-12、AT-13、AT-14）。
/// 只扫描生产项目源码（Domain / Application / Infrastructure / Desktop），不含测试工程。
/// </summary>
[TestClass]
public sealed class CodeHygieneTests
{
    private static IEnumerable<string> ProductionFiles() =>
        RepoLayout.ProductionProjects.SelectMany(RepoLayout.SourceFiles);

    [TestMethod]
    public void FileLength_Limit()
    {
        var violations = ProductionFiles()
            .Where(f => File.ReadAllLines(f).Length > 400)
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "以下 .cs 超过 400 行：" + string.Join(", ", violations.Select(Path.GetFileName)));
    }

    [TestMethod]
    public void NoMdTtsPlayFlag()
    {
        var violations = ProductionFiles()
            .Where(f => File.ReadAllText(f).Contains("--play", StringComparison.Ordinal))
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "以下文件含 --play 字符串：" + string.Join(", ", violations.Select(Path.GetFileName)));
    }

    [TestMethod]
    public void TransitionsAreTableDriven()
    {
        var pattern = new Regex(@"switch\s*\([^)]*(state|status)[^)]*\)", RegexOptions.IgnoreCase);

        var violations = ProductionFiles()
            .Where(f => pattern.IsMatch(File.ReadAllText(f)))
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "以下文件存在散落的 switch(state/status) 判断：" + string.Join(", ", violations.Select(Path.GetFileName)));
    }

    [TestMethod]
    public void AllAbstractionsInDomain()
    {
        var pattern = new Regex(@"\binterface\s+(I\w*(Engine|Service))\b");

        var violations = ProductionFiles()
            .Where(f => pattern.IsMatch(File.ReadAllText(f)))
            .Where(f => !IsUnderDomainAbstractions(f))
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "以下 I*Engine / I*Service 接口未定义在 Domain.Abstractions：" +
            string.Join(", ", violations.Select(Path.GetFileName)));
    }

    [TestMethod]
    public void NoBlockingOnUiThread()
    {
        var violations = RepoLayout.SourceFiles(RepoLayout.DesktopProject)
            .Where(f => FileContainsBlocking(f))
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "Desktop 存在阻塞 UI 线程的调用：" + string.Join(", ", violations.Select(Path.GetFileName)));
    }

    private static bool IsUnderDomainAbstractions(string file)
    {
        var abstractions = Path.Combine(RepoLayout.DomainProject, "Abstractions") + Path.DirectorySeparatorChar;
        return file.StartsWith(abstractions, StringComparison.OrdinalIgnoreCase);
    }

    private static bool FileContainsBlocking(string file)
    {
        var text = File.ReadAllText(file);
        return text.Contains(".Result", StringComparison.Ordinal) || text.Contains(".Wait(", StringComparison.Ordinal);
    }
}
