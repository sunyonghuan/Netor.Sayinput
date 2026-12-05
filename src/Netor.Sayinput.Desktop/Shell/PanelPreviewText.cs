namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 未定稿草稿的显示裁剪（语音识别/策划/01 §7.4）。
/// <para>
/// 草稿是覆盖式快照，说不完就一直长。面板正文高度有上限，草稿又不可滚动查看历史
/// （它本来就不是给用户回读的内容），所以只保留末尾若干字符——用户正在说的永远是最后那几个字。
/// </para>
/// <para>
/// 抽成纯函数是为了能直接锁住：这是「超出可视高度」这条规则里唯一有分支的部分，
/// 其余交给布局。
/// </para>
/// </summary>
public static class PanelPreviewText
{
    /// <summary>
    /// 草稿保留的末尾字符数。约合 320px 宽度下的 8 行（每行约 20 个汉字），
    /// 与 <c>ui.panelMaxHeight</c> 的默认可视高度相当。
    /// </summary>
    public const int MaxLength = 160;

    /// <summary>截取末尾 <paramref name="maxLength"/> 个字符，被截断时前置省略号。</summary>
    public static string Tail(string? text, int maxLength = MaxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (maxLength <= 0 || text.Length <= maxLength)
        {
            return text;
        }

        // 起点落在代理对中间时往后挪一位，避免切出半个字符变成方块。
        var start = text.Length - maxLength;
        if (char.IsLowSurrogate(text[start]))
        {
            start++;
        }

        return "…" + text[start..];
    }
}
