using System.Text.RegularExpressions;

namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// 开发期（<c>dotnet run</c>）能看到 <c>speechs/</c> 供应商的布局前提（05 §8、07 §4.7）。
/// 这一类问题只在运行期暴露：安装目录取 <c>AppContext.BaseDirectory</c>，
/// 仓库根 <c>speechs/</c> 与宿主 RID 的子进程产物都不会自己出现在输出目录里。
/// 用声明式断言把三件事钉住，避免后续重构悄悄弄丢。
/// </summary>
[TestClass]
public sealed class DevelopmentSpeechsLayoutTests
{
    private static string DesktopProjectFile =>
        Path.Combine(RepoLayout.DesktopProject, "Netor.Sayinput.Desktop.csproj");

    private static string GitIgnoreFile => Path.Combine(RepoLayout.RootDirectory, ".gitignore");

    private static string DevProvidersScript =>
        Path.Combine(RepoLayout.RootDirectory, "scripts", "dev-providers.ps1");

    [TestMethod]
    public void Desktop构建后把仓库speechs挂到输出目录()
    {
        var csproj = File.ReadAllText(DesktopProjectFile);

        var target = Regex.Match(
            csproj,
            @"<Target\s+Name=""LinkLocalSpeechs""\s+AfterTargets=""Build""[^>]*>(?<body>.*?)</Target>",
            RegexOptions.Singleline);

        Assert.IsTrue(
            target.Success,
            "Desktop.csproj 缺少 LinkLocalSpeechs（AfterTargets=Build）目标，dotnet run 时输出目录不会有 speechs/，"
            + "供应商下拉与命令按钮都会是空的。");

        var body = target.Groups["body"].Value;

        StringAssert.Contains(body, "speechs", "LinkLocalSpeechs 目标必须把仓库 speechs/ 挂到输出目录");
        StringAssert.Contains(body, "mklink /J", "Windows 下用目录联接，不复制文件");
        StringAssert.Contains(body, "ln -sfn", "非 Windows 下用符号链接");
        StringAssert.Contains(body, "$(TargetDir)", "目标必须写到 $(TargetDir)，即 AppContext.BaseDirectory");
    }

    [TestMethod]
    public void 子进程发布产物不入库()
    {
        var gitignore = File.ReadAllText(GitIgnoreFile);

        // 产物总量约 5 MB × 供应商 × RID，入库会污染历史；manifest 与 README 例外。
        // 可执行体名不再是固定的 provider，所以断言 RID 子目录整体忽略，而不是写死某个文件名。
        StringAssert.Contains(gitignore, "speechs/*/*/*", "缺少 speechs RID 子目录产物的忽略规则");
        StringAssert.Contains(gitignore, "!speechs/**/manifest.json", "manifest.json 必须入库");
    }

    [TestMethod]
    public void 开发期脚本与发布脚本用同一套工程命名规则()
    {
        Assert.IsTrue(File.Exists(DevProvidersScript), $"缺少开发期供应商脚本：{DevProvidersScript}");

        var dev = File.ReadAllText(DevProvidersScript);
        var release = File.ReadAllText(Path.Combine(RepoLayout.RootDirectory, "scripts", "release.ps1"));

        // 两条路径都必须能由 provider id 推导到工程；漂移会让其中一边找不到 csproj。
        foreach (var script in new[] { dev, release })
        {
            StringAssert.Contains(
                script,
                "src/providers/Netor.Sayinput.Providers.$suffix/Netor.Sayinput.Providers.$suffix.csproj",
                "工程命名规则必须与 release.ps1 一致：id 的连字符分段转 PascalCase");
        }

        // 可执行体名（05 §3.2）同样由 id 推导：<rid>/<段名>(.exe)。两个脚本各持一份实现，
        // 所以只断言两边都定义了同一函数名与同一拼接写法，避免一边改成 provider 而另一边漏改。
        foreach (var script in new[] { dev, release })
        {
            StringAssert.Contains(script, "Get-ProviderExecutableName", "必须由 id 推导可执行体名，不得写死 provider");
            StringAssert.Contains(script, "-split '-'", "段名规则：按连字符分段后逐段首字母大写");
            Assert.IsFalse(
                script.Contains("'provider.exe'", StringComparison.Ordinal),
                "不得再把 provider.exe 当作固定文件名");
        }

        // 脚本的落盘位置必须就是 manifest 的 entry 首段（<rid>），否则校验器仍判不可用。
        StringAssert.Contains(dev, "speechs", "产物必须落在 speechs/<id>/<rid>/ 下");
        StringAssert.Contains(dev, "-p:PublishAot=true", "子进程必须是 Native AOT 单文件");
    }
}
