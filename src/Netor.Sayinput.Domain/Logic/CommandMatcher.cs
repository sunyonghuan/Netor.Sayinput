using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>整句命令匹配。去空白和句末标点，不做包含匹配（03 §11.1）。</summary>
public static class CommandMatcher
{
    private static readonly char[] TrailingPunctuation = ['。', '！', '？', '.', '!', '?', '…', '~'];

    public static VoiceCommand Match(string? text, CommandOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var normalized = Normalize(text);
        if (normalized.Length == 0)
        {
            return VoiceCommand.None;
        }

        if (Hits(normalized, options.Send))
        {
            return VoiceCommand.Send;
        }

        if (Hits(normalized, options.ConfirmDialog))
        {
            return VoiceCommand.ConfirmDialog;
        }

        if (Hits(normalized, options.Polish))
        {
            return VoiceCommand.Polish;
        }

        if (Hits(normalized, options.Sleep))
        {
            return VoiceCommand.Sleep;
        }

        if (Hits(normalized, options.Quit))
        {
            return VoiceCommand.Quit;
        }

        if (Hits(normalized, options.ToDictation))
        {
            return VoiceCommand.ToDictation;
        }

        if (Hits(normalized, options.Undo))
        {
            return VoiceCommand.Undo;
        }

        if (Hits(normalized, options.Clear))
        {
            return VoiceCommand.Clear;
        }

        return VoiceCommand.None;
    }

    public static string Normalize(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        while (value.Length > 0 && IsTrailing(value[^1]))
        {
            value = value[..^1].TrimEnd();
        }

        return value;
    }

    private static bool Hits(string text, IReadOnlyList<string>? words)
    {
        if (words is null)
        {
            return false;
        }

        foreach (var word in words)
        {
            if (string.Equals(text, Normalize(word), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTrailing(char value)
    {
        foreach (var item in TrailingPunctuation)
        {
            if (item == value)
            {
                return true;
            }
        }

        return false;
    }
}
