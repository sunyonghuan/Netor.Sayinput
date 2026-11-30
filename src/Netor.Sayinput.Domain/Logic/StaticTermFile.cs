namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 静态术语表的编辑视图：把 terms.txt 还原成「一行一个词」的可读文本，再把编辑结果写回。
/// 设计取舍：界面只暴露纯词表，注释不进编辑框；但注释（尤其候选池）在写回时必须原样保留，
/// 否则用户保存一次就会丢掉整份候选池。
/// 注释分两段处理：第一个词条之前的注释算「头部注释」，之后的所有注释算「尾部注释」，
/// 写回时头部在前、词条居中、尾部在最后。同一份文件反复读写结果稳定（幂等）。
/// </summary>
public static class StaticTermFile
{
    /// <summary>新文件的默认头注释。</summary>
    public const string DefaultHeaderComment =
        "# Sayinput 静态术语\n" +
        "# 一行一个词。以 # 开头的行是注释，空行会被忽略。\n" +
        "# 只有前 hotwords.staticMaxTerms 个词会真正进入偏置，多出来的会被丢弃。\n";

    /// <summary>
    /// 把文件内容还原成编辑文本：只留词条，一行一个，按原顺序，重复只留第一个。
    /// 编辑框里不出现注释，用户不需要理解注释语法。
    /// </summary>
    public static string ToEditorText(string? fileContent)
    {
        var terms = Parse(fileContent);
        return terms.Count == 0 ? string.Empty : string.Join('\n', terms);
    }

    /// <summary>
    /// 把编辑文本合成为文件内容。头部注释与尾部注释都从 <paramref name="existingFileContent"/> 沿用；
    /// 旧内容为空时使用 <see cref="DefaultHeaderComment"/>。
    /// </summary>
    public static string FromEditorText(string editorText, string? existingFileContent = null)
    {
        ArgumentNullException.ThrowIfNull(editorText);
        var terms = Normalize(editorText);
        var (header, tail) = SplitComments(existingFileContent);

        var builder = new System.Text.StringBuilder();
        builder.Append(header.Count > 0 ? string.Join('\n', header) : DefaultHeaderComment.TrimEnd('\n'));
        builder.Append('\n');

        foreach (var term in terms)
        {
            builder.Append(term);
            builder.Append('\n');
        }

        if (tail.Count > 0)
        {
            builder.Append('\n');
            builder.Append(string.Join('\n', tail));
            builder.Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>
    /// 从编辑文本解析词条：按行切分，行内再按逗号、顿号、分号切开，去首尾空白，
    /// 跳过空行与 # 注释行，按出现顺序去重。允许用户一次粘贴多个词。
    /// </summary>
    public static IReadOnlyList<string> Normalize(string? editorText)
    {
        if (string.IsNullOrWhiteSpace(editorText))
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in editorText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmedLine = line.Trim();
            if (trimmedLine.Length == 0 || trimmedLine[0] == '#')
            {
                continue;
            }

            foreach (var piece in trimmedLine.Split([',', '，', '、', ';', '；'], StringSplitOptions.RemoveEmptyEntries))
            {
                var term = piece.Trim();
                if (term.Length > 0 && seen.Add(term))
                {
                    result.Add(term);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 解析文件里的词条：逐行去空白，跳过空行与 # 注释，按顺序去重。
    /// 与 <see cref="Normalize"/> 的区别是不把行内逗号当分隔符 —— 文件里的一整行就是一个词。
    /// </summary>
    public static IReadOnlyList<string> Parse(string? fileContent)
    {
        if (string.IsNullOrWhiteSpace(fileContent))
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in fileContent.Split('\n'))
        {
            var term = line.Trim();
            if (term.Length == 0 || term[0] == '#')
            {
                continue;
            }

            if (seen.Add(term))
            {
                result.Add(term);
            }
        }

        return result;
    }

    /// <summary>
    /// 拆出头部注释与尾部注释。头部 = 第一个词条之前的所有注释行；
    /// 尾部 = 之后的所有注释行（候选池就在这一段）。
    /// </summary>
    private static (List<string> Header, List<string> Tail) SplitComments(string? fileContent)
    {
        var header = new List<string>();
        var tail = new List<string>();
        if (string.IsNullOrWhiteSpace(fileContent))
        {
            return (header, tail);
        }

        var sawTerm = false;
        foreach (var raw in fileContent.Split('\n'))
        {
            var line = raw.TrimEnd('\r').TrimEnd();
            if (line.Length == 0)
            {
                continue;
            }

            if (line[0] == '#')
            {
                if (sawTerm)
                {
                    tail.Add(line);
                }
                else
                {
                    header.Add(line);
                }

                continue;
            }

            sawTerm = true;
        }

        return (header, tail);
    }
}
