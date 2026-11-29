namespace Netor.Sayinput.Desktop.Shell;

/// <summary>减少动画：配置优先，System 时跟随系统动画开关。字号填 reduce 仍视为开启。</summary>
public static class MotionPreference
{
    public static bool Reduce(string? mode, string? legacyFont)
    {
        if (string.Equals(legacyFont, "reduce", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(mode, "On", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, "reduce", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Accessibility.SystemAnimationsDisabled;
    }
}
