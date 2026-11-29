using Avalonia.Media;

namespace Netor.Sayinput.Desktop.Controls;

/// <summary>设置页配色，对齐界面原型的浅色 / 深色 token。</summary>
public static class ShellPalette
{
    public static bool Dark { get; private set; }

    public static Color Page => Parse(Dark ? "#0E1420" : "#F4F6F9");

    public static Color Nav => Parse(Dark ? "#1A2233" : "#F7F9FB");

    public static Color Surface => Parse(Dark ? "#161D2C" : "#FFFFFF");

    public static Color Ink => Parse(Dark ? "#E2E8F2" : "#1F2733");

    public static Color Muted => Parse(Dark ? "#A7B1C2" : "#6B7684");

    public static Color Faint => Parse(Dark ? "#6D7890" : "#9AA4B2");

    public static Color Line => Parse(Dark ? "#2A3346" : "#E2E6EC");

    public static Color LineStrong => Parse(Dark ? "#3A4559" : "#C9D0DA");

    public static Color Brand => Parse("#14B8A6");

    public static Color BrandText => Parse(Dark ? "#6EE7D4" : "#0D9488");

    public static Color BrandSoft => Parse(Dark ? "#14332F" : "#ECFDF9");

    public static Color Track => Parse(Dark ? "#3A4559" : "#1F2733");

    public static Color Kbd => Parse(Dark ? "#1A2233" : "#F7F9FB");

    public static event Action? Changed;

    public static void Apply(bool dark)
    {
        Dark = dark;
        Changed?.Invoke();
    }

    public static SolidColorBrush Brush(Color color) => new(color);

    private static Color Parse(string hex) => Color.Parse(hex);
}
