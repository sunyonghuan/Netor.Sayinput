using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>整句精确匹配命令词，不做包含匹配。</summary>
public static class CommandMatcher
{
    private static readonly char[] TrailingPunctuation = ['。', '！', '？', '.', '!', '?', '…', '~'];

    public static VoiceCommand Match(string? text, CommandOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = Normalize(text);
        if (value.Length == 0) return VoiceCommand.None;
        if (Hits(value, options.Send)) return VoiceCommand.Send;
        if (Hits(value, options.ConfirmDialog)) return VoiceCommand.ConfirmDialog;
        if (Hits(value, options.Polish)) return VoiceCommand.Polish;
        if (Hits(value, options.Sleep)) return VoiceCommand.Sleep;
        if (Hits(value, options.CancelSession)) return VoiceCommand.CancelSession;
        if (Hits(value, options.Quit)) return VoiceCommand.Quit;
        if (Hits(value, options.ToDictation)) return VoiceCommand.ToDictation;
        if (Hits(value, options.ToAssistant)) return VoiceCommand.ToAssistant;
        if (Hits(value, options.Undo)) return VoiceCommand.Undo;
        if (Hits(value, options.Backspace)) return VoiceCommand.Backspace;
        if (Hits(value, options.Clear)) return VoiceCommand.Clear;
        return VoiceCommand.None;
    }

    public static string Normalize(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        while (value.Length > 0 && Array.IndexOf(TrailingPunctuation, value[^1]) >= 0) value = value[..^1].TrimEnd();
        return value;
    }

    private static bool Hits(string text, IReadOnlyList<string>? words) => words?.Any(word => string.Equals(text, Normalize(word), StringComparison.Ordinal)) == true;
}
