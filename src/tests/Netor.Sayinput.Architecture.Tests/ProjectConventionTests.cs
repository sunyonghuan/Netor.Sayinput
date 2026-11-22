using System.Text.RegularExpressions;

namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// 项目约定类架构测试（08 §2 AT-09、AT-15）。
/// </summary>
[TestClass]
public sealed class ProjectConventionTests
{
    [TestMethod]
    public void NoGifAssets()
    {
        var roots = new[] { RepoLayout.ResDirectory, RepoLayout.ResourcesDirectory };
        var violations = roots
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            .Where(f => f.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "资源目录存在 .gif 文件（禁止 GIF 动效）：" + string.Join(", ", violations));
    }

    [TestMethod]
    public void TreatWarningsAsErrors()
    {
        var buildProps = Path.Combine(RepoLayout.SrcDirectory, "Directory.Build.props");
        Assert.IsTrue(File.Exists(buildProps), "缺少 src/Directory.Build.props");

        var propsText = File.ReadAllText(buildProps);
        var enabled = Regex.IsMatch(
            propsText,
            @"<TreatWarningsAsErrors>\s*true\s*</TreatWarningsAsErrors>");
        Assert.IsTrue(enabled, "Directory.Build.props 未启用 TreatWarningsAsErrors");

        // 任何项目文件不得显式关闭该约定。
        var csprojFiles = RepoLayout.ProductionProjects
            .SelectMany(d => Directory.EnumerateFiles(d, "*.csproj"));
        var overrides = csprojFiles
            .Where(f => Regex.IsMatch(
                File.ReadAllText(f),
                @"<TreatWarningsAsErrors>\s*false\s*</TreatWarningsAsErrors>"))
            .ToArray();

        Assert.AreEqual(
            0,
            overrides.Length,
            "以下项目显式关闭了 TreatWarningsAsErrors：" + string.Join(", ", overrides.Select(Path.GetFileName)));
    }
}
