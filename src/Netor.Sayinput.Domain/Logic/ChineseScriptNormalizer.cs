namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 繁体到简体的常用字替换。不是完整 OpenCC 字表；未收录的字保持原样。
/// output.simplified 关闭时原样返回。
/// </summary>
public static class ChineseScriptNormalizer
{
    // 左右等长。只收口语转写里常见的繁体形。
    private const string Traditional =
        "們來這個說對時會後還為發現開關長門問間電車東書學國語話點線經過從與無應該並實際裡麼嗎讓給見聽見認請謝親頭體業產進運動機氣網頁風飛馬鳥魚龍雲齊齒歡愛貝車門電網體";

    private const string Simplified =
        "们来这个说对时会后还为发现开关长门问间电车东书学国语话点线经过从与无应该并实际里么吗让给见听见认请谢亲头体业产进运动机气网页风飞马鸟鱼龙云齐齿欢爱贝车门电网体";

    public static string ToSimplified(string? text, bool enabled)
    {
        if (!enabled || string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var chars = text.ToCharArray();
        var changed = false;
        for (var i = 0; i < chars.Length; i++)
        {
            var index = Traditional.IndexOf(chars[i]);
            if (index < 0)
            {
                continue;
            }

            chars[i] = Simplified[index];
            changed = true;
        }

        return changed ? new string(chars) : text;
    }
}
