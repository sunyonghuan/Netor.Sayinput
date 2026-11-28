using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

internal static class WindowsKeyMap
{
    public static string? ToCanonical(uint virtualKey) => virtualKey switch
    {
        0x5B => KeyName.LeftWindows,
        0x5C => KeyName.RightWindows,
        0xA4 => KeyName.LeftAlt,
        0xA5 => KeyName.RightAlt,
        0x12 => KeyName.Alt,
        0xA0 => KeyName.LeftShift,
        0xA1 => KeyName.RightShift,
        0x10 => KeyName.Shift,
        0xA2 => KeyName.LeftCtrl,
        0xA3 => KeyName.RightCtrl,
        0x11 => KeyName.Ctrl,
        0x20 => KeyName.Space,
        0x0D => KeyName.Enter,
        0x1B => KeyName.Escape,
        0x08 => KeyName.Backspace,
        0x09 => KeyName.Tab,
        0x26 => KeyName.Up,
        0x28 => KeyName.Down,
        0x25 => KeyName.Left,
        0x27 => KeyName.Right,
        >= 0x41 and <= 0x5A => KeyName.Letter((char)('A' + (virtualKey - 0x41))),
        >= 0x30 and <= 0x39 => KeyName.Letter((char)('0' + (virtualKey - 0x30))),
        >= 0x70 and <= 0x7B => KeyName.Function((int)(virtualKey - 0x70 + 1)),
        _ => null,
    };

    public static ushort? ToVirtualKey(string canonical) => canonical switch
    {
        KeyName.LeftWindows => 0x5B,
        KeyName.RightWindows => 0x5C,
        KeyName.LeftAlt => 0xA4,
        KeyName.RightAlt => 0xA5,
        KeyName.Alt => 0x12,
        KeyName.LeftShift => 0xA0,
        KeyName.RightShift => 0xA1,
        KeyName.Shift => 0x10,
        KeyName.LeftCtrl => 0xA2,
        KeyName.RightCtrl => 0xA3,
        KeyName.Ctrl => 0x11,
        KeyName.Space => 0x20,
        KeyName.Enter => 0x0D,
        KeyName.Escape => 0x1B,
        KeyName.Backspace => 0x08,
        KeyName.Tab => 0x09,
        KeyName.Up => 0x26,
        KeyName.Down => 0x28,
        KeyName.Left => 0x25,
        KeyName.Right => 0x27,
        _ => LetterOrFunction(canonical),
    };

    private static ushort? LetterOrFunction(string canonical)
    {
        if (canonical.Length == 1 && canonical[0] is >= 'a' and <= 'z')
        {
            return (ushort)(0x41 + canonical[0] - 'a');
        }

        if (canonical.Length == 1 && canonical[0] is >= '0' and <= '9')
        {
            return (ushort)(0x30 + canonical[0] - '0');
        }

        if (canonical.Length is 2 or 3
            && canonical[0] == 'f'
            && int.TryParse(canonical[1..], out var number)
            && number is >= 1 and <= 12)
        {
            return (ushort)(0x70 + number - 1);
        }

        return null;
    }
}
