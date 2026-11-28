namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// AT-08：ViewModel 与 Service 中不得出现中文字面量（文案应走资源，02 §5 / 08 §2）。
/// 按「文件名与类型同名」约定，定位文件名以 ViewModel.cs / Service.cs 结尾的源码。
/// 只查字符串字面量：本仓库注释统一用中文，注释不属于文案资源，不计入违规。
/// </summary>
[TestClass]
public sealed class UiTextTests
{
    [TestMethod]
    public void NoHardcodedUiText()
    {
        var roots = new[] { RepoLayout.DesktopProject, RepoLayout.ApplicationProject };
        var violations = roots
            .SelectMany(RepoLayout.SourceFiles)
            .Where(IsViewModelOrServiceFile)
            .Where(f => ContainsChineseLiteral(File.ReadAllText(f)))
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

    /// <summary>逐字符走查：跳过注释与字符字面量，只在字符串字面量内找中文。</summary>
    private static bool ContainsChineseLiteral(string code)
    {
        var index = 0;
        var inString = false;
        var verbatim = false;

        while (index < code.Length)
        {
            var current = code[index];

            if (!inString)
            {
                if (current == '/' && Peek(code, index + 1) == '/')
                {
                    index = SkipLine(code, index);
                    continue;
                }

                if (current == '/' && Peek(code, index + 1) == '*')
                {
                    index = SkipBlockComment(code, index);
                    continue;
                }

                if (current == '\'')
                {
                    index = SkipCharLiteral(code, index);
                    continue;
                }

                if (current == '@' && Peek(code, index + 1) == '"')
                {
                    inString = true;
                    verbatim = true;
                    index += 2;
                    continue;
                }

                if (current == '"')
                {
                    inString = true;
                    verbatim = false;
                    index++;
                    continue;
                }

                index++;
                continue;
            }

            if (verbatim && current == '"')
            {
                if (Peek(code, index + 1) == '"')
                {
                    index += 2;
                    continue;
                }

                inString = false;
                index++;
                continue;
            }

            if (!verbatim && current == '\\')
            {
                index += 2;
                continue;
            }

            if (!verbatim && current == '"')
            {
                inString = false;
                index++;
                continue;
            }

            if (!verbatim && current == '\n')
            {
                inString = false;
                index++;
                continue;
            }

            if (current >= '\u4E00' && current <= '\u9FFF')
            {
                return true;
            }

            index++;
        }

        return false;
    }

    private static int SkipLine(string code, int index)
    {
        while (index < code.Length && code[index] != '\n')
        {
            index++;
        }

        return index;
    }

    private static int SkipBlockComment(string code, int index)
    {
        index += 2;
        while (index + 1 < code.Length)
        {
            if (code[index] == '*' && code[index + 1] == '/')
            {
                return index + 2;
            }

            index++;
        }

        return code.Length;
    }

    private static int SkipCharLiteral(string code, int index)
    {
        index++;
        while (index < code.Length && code[index] != '\'')
        {
            if (code[index] == '\\')
            {
                index++;
            }

            index++;
        }

        return index + 1;
    }

    private static char Peek(string code, int index) =>
        index < code.Length ? code[index] : '\0';
}
