namespace Netor.Sayinput.Domain.Logic;

/// <summary>把配置和平台键码收成同一套名字，供组合键比较。</summary>
public static class KeyName
{
    public const string LeftWindows = "left windows";
    public const string RightWindows = "right windows";
    public const string LeftAlt = "left alt";
    public const string RightAlt = "right alt";
    public const string Alt = "alt";
    public const string LeftShift = "left shift";
    public const string RightShift = "right shift";
    public const string Shift = "shift";
    public const string LeftCtrl = "left ctrl";
    public const string RightCtrl = "right ctrl";
    public const string Ctrl = "ctrl";
    public const string Space = "space";
    public const string Enter = "enter";
    public const string Escape = "escape";
    public const string Backspace = "backspace";
    public const string Tab = "tab";
    public const string Up = "up";
    public const string Down = "down";
    public const string Left = "left";
    public const string Right = "right";

    private static readonly string[] Letters =
    [
        "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m",
        "n", "o", "p", "q", "r", "s", "t", "u", "v", "w", "x", "y", "z",
    ];

    private static readonly string[] Digits = ["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];

    private static readonly string[] Functions = ["f1", "f2", "f3", "f4", "f5", "f6", "f7", "f8", "f9", "f10", "f11", "f12"];

    public static string Canonical(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = string.Join(
            ' ',
            raw.Trim().ToLowerInvariant().Replace('_', ' ').Replace('-', ' ')
                .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return text switch
        {
            "left windows" or "left window" or "left win" or "lwin" or "left super" or "left meta"
                or "left command" or "left cmd" => LeftWindows,
            "right windows" or "right win" or "rwin" or "right super" or "right meta"
                or "right command" or "right cmd" => RightWindows,
            "windows" or "win" or "super" or "meta" or "command" or "cmd" => LeftWindows,
            "left alt" or "left option" or "lalt" => LeftAlt,
            "right alt" or "right option" or "ralt" => RightAlt,
            "alt" or "option" => Alt,
            "left shift" or "lshift" => LeftShift,
            "right shift" or "rshift" => RightShift,
            "shift" => Shift,
            "left ctrl" or "left control" or "lctrl" or "lcontrol" => LeftCtrl,
            "right ctrl" or "right control" or "rctrl" => RightCtrl,
            "ctrl" or "control" => Ctrl,
            "return" or "enter" => Enter,
            "esc" or "escape" => Escape,
            "space" or "spacebar" => Space,
            "backspace" or "bksp" => Backspace,
            "tab" => Tab,
            "up" => Up,
            "down" => Down,
            "left" => Left,
            "right" => Right,
            _ => LetterOrDigit(text) ?? text,
        };
    }

    public static string? Letter(char value)
    {
        if (value is >= 'A' and <= 'Z')
        {
            return Letters[value - 'A'];
        }

        if (value is >= 'a' and <= 'z')
        {
            return Letters[value - 'a'];
        }

        if (value is >= '0' and <= '9')
        {
            return Digits[value - '0'];
        }

        return null;
    }

    public static string? Function(int number) =>
        number is >= 1 and <= 12 ? Functions[number - 1] : null;

    private static string? LetterOrDigit(string text)
    {
        if (text.Length != 1)
        {
            return null;
        }

        return Letter(text[0]);
    }
}
