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

    /// <summary>
    /// 裁剪/AOT 警告必须在日常构建阶段就对生产工程报错。
    /// 否则本仓自己的 IL2026/IL3050 会拖到 AOT 发布才暴露，而发布期又只能靠脚本「事后查」。
    /// </summary>
    [TestMethod]
    public void ProductionProjects_EnableAotAnalyzers()
    {
        var buildProps = Path.Combine(RepoLayout.SrcDirectory, "Directory.Build.props");
        var propsText = File.ReadAllText(buildProps);

        Assert.IsTrue(
            propsText.Contains("<IsAotCompatible", StringComparison.Ordinal),
            "src/Directory.Build.props 未为生产工程启用 IsAotCompatible");

        // 测试工程不参与 AOT 发布，且断言/反射代码天然触发 IL 警告，必须从条件里排除。
        Assert.IsTrue(
            propsText.Contains("MSBuildProjectName.EndsWith('.Tests')", StringComparison.Ordinal),
            "IsAotCompatible 的排除条件必须按项目名 .Tests 后缀判断");
    }

    /// <summary>
    /// 发布脚本不得再用「所有 ILC 警告一律忽略」的口径过关，必须对照基线账本逐条判定。
    /// </summary>
    [TestMethod]
    public void ReleaseScript_UsesAotWarningBaseline()
    {
        var script = Path.Combine(RepoLayout.RootDirectory, "scripts", "release.ps1");
        Assert.IsTrue(File.Exists(script), "缺少 scripts/release.ps1");

        var text = File.ReadAllText(script);
        Assert.IsTrue(
            text.Contains("Assert-AotWarnings", StringComparison.Ordinal),
            "release.ps1 未对照 build/aot-warnings.txt 基线判定第三方 ILC 警告");

        // 总开关一旦被关掉，本仓自己的编译警告也会一起降级，属于倒退。
        Assert.IsFalse(
            text.Contains("'-p:TreatWarningsAsErrors=false'", StringComparison.Ordinal),
            "release.ps1 不得用 -p:TreatWarningsAsErrors=false 全局关闭警告错误化；" +
            "如需放宽 ILC 请只设 IlcTreatWarningsAsErrors=false");

        var baseline = Path.Combine(RepoLayout.RootDirectory, "build", "aot-warnings.txt");
        Assert.IsTrue(File.Exists(baseline), "缺少 build/aot-warnings.txt 基线文件");
    }
}
