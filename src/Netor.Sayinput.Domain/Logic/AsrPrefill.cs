namespace Netor.Sayinput.Domain.Logic;

/// <summary>去掉转写预填前缀。前缀本身不计入置信度（04 §5.1）。</summary>
public static class AsrPrefill
{
    /// <summary>服务端若回显 <c>language {language}&lt;asr_text&gt;</c>，只保留正文。</summary>
    public static string Strip(string text, string language)
    {
        ArgumentNullException.ThrowIfNull(text);
        var marker = "language " + (string.IsNullOrWhiteSpace(language) ? "Chinese" : language.Trim()) + "<asr_text>";
        if (text.StartsWith(marker, StringComparison.Ordinal))
        {
            return text[marker.Length..];
        }

        return text;
    }
}
