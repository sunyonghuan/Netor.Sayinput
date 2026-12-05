namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// 主程序不得出现供应商专属分支（02 §13 C-13、05 §5.2）。
/// 判据只看生产源码里的<b>字符串字面量</b>：注释、文档链接、manifest 路径都允许出现 echo。
/// </summary>
[TestClass]
public sealed class ProviderNeutralityTests
{
    /// <summary>仓库内首批供应商 id（speechs/ 下的目录名，不含 README）。</summary>
    private static readonly string[] KnownProviderIds = ["echo", "mosslive", "qianwen-asr"];

    [TestMethod]
    public void 生产代码里没有按providerId字面量的分支()
    {
        var offenders = new List<string>();

        foreach (var file in RepoLayout.ProductionProjects.SelectMany(RepoLayout.SourceFiles))
        {
            var lines = File.ReadAllLines(file);

            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index].TrimStart();
                if (line.StartsWith("//", StringComparison.Ordinal)
                    || line.StartsWith("///", StringComparison.Ordinal)
                    || line.StartsWith('*'))
                {
                    continue;
                }

                foreach (var id in KnownProviderIds)
                {
                    if (ContainsLiteral(line, id))
                    {
                        offenders.Add($"{Path.GetFileName(file)}:{index + 1}: {line.Trim()}");
                    }
                }
            }
        }

        Assert.AreEqual(
            0,
            offenders.Count,
            "主程序出现供应商 id 字面量（05 §5.2 要求无 providerId 专用分支）：" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// 判定「字符串字面量里包含 id」：只认 <c>"echo"</c> 或 <c>"… echo …"</c> 这种被引号包住的内容，
    /// 避免把 <c>foreach</c>（含 echo 字母序列）之类误判。
    /// </summary>
    private static bool ContainsLiteral(string line, string id)
    {
        var position = 0;

        while (position < line.Length)
        {
            var start = line.IndexOf('"', position);
            if (start < 0)
            {
                return false;
            }

            var end = line.IndexOf('"', start + 1);
            if (end < 0)
            {
                return false;
            }

            var literal = line[(start + 1)..end];
            if (literal.Contains(id, StringComparison.Ordinal))
            {
                return true;
            }

            position = end + 1;
        }

        return false;
    }
}
