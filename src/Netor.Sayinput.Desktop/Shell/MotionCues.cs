namespace Netor.Sayinput.Desktop.Shell;

/// <summary>把警告文案归成胶囊抖动。焦点缺失才抖动，普通警告不抖。</summary>
public static class MotionCues
{
    public static bool IsFocusMiss(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return text.Contains("焦点", StringComparison.Ordinal)
            || text.Contains("输入框", StringComparison.Ordinal)
            || text.Contains("TargetNotFound", StringComparison.Ordinal);
    }
}
