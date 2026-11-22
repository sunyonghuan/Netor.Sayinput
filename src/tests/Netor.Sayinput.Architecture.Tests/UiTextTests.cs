using System.Text.RegularExpressions;

namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// AT-08：ViewModel 与 Service 中不得出现中文字面量（文案应走资源，02 §5 / 08 §2）。
/// 按「文件名与类型同名」约定，定位文件名以 ViewModel.cs / Service.cs 结尾的源码。
/// </summary>
[TestClass]
public sealed class UiTextTests
{
    private static readonly Regex Cjk = new(@"[\u4E00-\u9FFF]");

    [TestMethod]
    public void NoHardcodedUiText()
    {
        var roots = new[] { RepoLayout.DesktopProject, RepoLayout.ApplicationProject };
        var violations = roots
            .SelectMany(RepoLayout.SourceFiles)
            .Where(IsViewModelOrServiceFile)
            .Where(f => Cjk.IsMatch(File.ReadAllText(f)))
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "以下 ViewModel/Service 含中文字面量（应走资源）：" +
            string.Join(", ", violations.Select(Path.GetFileName)));
    }

    private static bool IsViewModelOrServiceFile(string file)
    {
        var name = Path.GetFileName(file);
        return name.EndsWith("ViewModel.cs", StringComparison.Ordinal)
            || name.EndsWith("Service.cs", StringComparison.Ordinal);
    }
}
