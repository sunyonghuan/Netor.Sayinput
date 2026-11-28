using System.Text;

namespace Netor.Sayinput.Infrastructure.Wake;

/// <summary>
/// 解析模型 tokens.txt。每行第一个字段是 token，其余是编号。空行忽略。
/// </summary>
internal static class KeywordTokenSet
{
    public static HashSet<string> Parse(ReadOnlySpan<byte> content)
    {
        var text = Encoding.UTF8.GetString(content);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        var set = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        while (index < text.Length)
        {
            var end = text.IndexOf('\n', index);
            if (end < 0)
            {
                end = text.Length;
            }

            var line = text.AsSpan(index, end - index).Trim();
            index = end + 1;
            if (line.IsEmpty)
            {
                continue;
            }

            var split = 0;
            while (split < line.Length && !char.IsWhiteSpace(line[split]))
            {
                split++;
            }

            set.Add(new string(line[..split]));
        }

        return set;
    }
}
