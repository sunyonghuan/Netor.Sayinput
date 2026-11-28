using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

internal static class X11KeyMap
{
    public static string? ToCanonical(ulong keysym) => keysym switch
    {
        0xFFEB or 0xFFE7 => KeyName.LeftWindows,
        0xFFEC or 0xFFE8 => KeyName.RightWindows,
        0xFFE9 => KeyName.LeftAlt,
        0xFFEA => KeyName.RightAlt,
        0xFFE1 => KeyName.LeftShift,
        0xFFE2 => KeyName.RightShift,
        0xFFE3 => KeyName.LeftCtrl,
        0xFFE4 => KeyName.RightCtrl,
        0x0020 => KeyName.Space,
        0xFF0D => KeyName.Enter,
        0xFF1B => KeyName.Escape,
        0xFF08 => KeyName.Backspace,
        0xFF09 => KeyName.Tab,
        0xFF52 => KeyName.Up,
        0xFF54 => KeyName.Down,
        0xFF51 => KeyName.Left,
        0xFF53 => KeyName.Right,
        >= 0xFFBE and <= 0xFFC9 => KeyName.Function((int)(keysym - 0xFFBE + 1)),
        >= 0x0061 and <= 0x007A => KeyName.Letter((char)keysym),
        >= 0x0041 and <= 0x005A => KeyName.Letter((char)keysym),
        >= 0x0030 and <= 0x0039 => KeyName.Letter((char)keysym),
        _ => null,
    };
}
