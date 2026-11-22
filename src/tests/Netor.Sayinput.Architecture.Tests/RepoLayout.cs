namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// 定位仓库根与各项目目录，供架构测试扫描源码与程序集（02 §2 / 08 §2）。
/// 通过测试程序集路径向上回溯，找到同时含 src/ 与 res/ 的仓库根，避免硬编码绝对路径。
/// </summary>
internal static class RepoLayout
{
    private static readonly string Root = FindRoot();

    public static string RootDirectory => Root;
    public static string SrcDirectory => Path.Combine(Root, "src");
    public static string ResDirectory => Path.Combine(Root, "res");
    public static string ResourcesDirectory => Path.Combine(Root, "resources");

    public static string DomainProject => Path.Combine(SrcDirectory, "Netor.Sayinput.Domain");
    public static string ApplicationProject => Path.Combine(SrcDirectory, "Netor.Sayinput.Application");
    public static string InfrastructureProject => Path.Combine(SrcDirectory, "Netor.Sayinput.Infrastructure");
    public static string DesktopProject => Path.Combine(SrcDirectory, "Netor.Sayinput.Desktop");

    public static IReadOnlyList<string> ProductionProjects =>
        [DomainProject, ApplicationProject, InfrastructureProject, DesktopProject];

    /// <summary>枚举项目下的源码 .cs 文件，排除 bin/obj 与生成文件。</summary>
    public static IEnumerable<string> SourceFiles(string project)
    {
        var sep = Path.DirectorySeparatorChar;
        var bin = $"{sep}bin{sep}";
        var obj = $"{sep}obj{sep}";

        return Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(bin, StringComparison.Ordinal))
            .Where(f => !f.Contains(obj, StringComparison.Ordinal))
            .Where(f => !f.EndsWith(".g.cs", StringComparison.Ordinal));
    }

    /// <summary>枚举 src 下全部源码 .cs（生产 + 测试），排除 bin/obj 与生成文件。</summary>
    public static IEnumerable<string> AllSourceFiles()
    {
        var sep = Path.DirectorySeparatorChar;
        var bin = $"{sep}bin{sep}";
        var obj = $"{sep}obj{sep}";

        return Directory.EnumerateFiles(SrcDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(bin, StringComparison.Ordinal))
            .Where(f => !f.Contains(obj, StringComparison.Ordinal))
            .Where(f => !f.EndsWith(".g.cs", StringComparison.Ordinal));
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src")) &&
                Directory.Exists(Path.Combine(dir.FullName, "res")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("未找到仓库根目录（需同时含 src 与 res）。");
    }
}
