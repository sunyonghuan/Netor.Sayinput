using Netor.Sayinput.Desktop.Controls;
using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Domain.Models;
namespace Netor.Sayinput.Desktop.Shell;

/// <summary>主窗口和玻璃面板的颜色。深色时替换默认浅色底，配置过的文字色保留。</summary>
public sealed class ShellChrome : Bindable
{
    private string _cardBrush = "#FFFFFFFF";
    private string _navBorder = "#22000000";
    private string _cardBorder = "#18000000";
    private string _dangerBrush = "#FFDC3535";
    private string _scrimBrush = "#66000000";
    private string _glassBrush = "#CCECEFF5";
    private string _glassBorder = "#66FFFFFF";
    private string _frozenBrush = "#FF228B22";
    private string _cleanBrush = "#FF111111";
    private string _rawBrush = "#FF000000";
    private string _hintBrush = "#FFA0A0A0";
    private string _lowConfBrush = "#FFDC3535";
    private string _pageBrush = "#FFF4F6F9";
    private string _navBrush = "#FFF7F9FB";
    private string _inkBrush = "#FF1F2733";
    private string _mutedBrush = "#FF6B7684";
    private string _faintBrush = "#FF9AA4B2";
    private string _brandBrush = "#FF14B8A6";
    private string _lineBrush = "#FFE2E6EC";

    public string CardBrush => _cardBrush;

    public string NavBorder => _navBorder;

    public string CardBorder => _cardBorder;

    public string DangerBrush => _dangerBrush;

    public string ScrimBrush => _scrimBrush;

    public string GlassBrush => _glassBrush;

    public string GlassBorder => _glassBorder;

    public string FrozenBrush => _frozenBrush;

    public string CleanBrush => _cleanBrush;

    public string RawBrush => _rawBrush;

    public string HintBrush => _hintBrush;

    public string LowConfBrush => _lowConfBrush;

    public string PageBrush => _pageBrush;

    public string NavBrush => _navBrush;

    public string InkBrush => _inkBrush;

    public string MutedBrush => _mutedBrush;

    public string FaintBrush => _faintBrush;

    public string BrandBrush => _brandBrush;

    public string LineBrush => _lineBrush;

    public void Apply(bool dark, UiOptions ui)
    {
        var high = Accessibility.HighContrast;
        var card = high
            ? (dark ? "#FF000000" : "#FFFFFFFF")
            : (dark ? "#FF1B2430" : "#FFFFFFFF");
        var glass = high
            ? card
            : dark && ColorText.IsDefaultTint(ui.PanelTint)
                ? "#CC1B2430"
                : ColorText.Tint(ui.PanelTint, "#CCECEFF5");
        Set(ref _cardBrush, card, nameof(CardBrush));
        Set(ref _navBorder, dark ? "#22FFFFFF" : "#22000000", nameof(NavBorder));
        Set(ref _cardBorder, dark ? "#28FFFFFF" : "#18000000", nameof(CardBorder));
        Set(ref _scrimBrush, high ? "#CC000000" : "#66000000", nameof(ScrimBrush));
        Set(ref _glassBrush, glass, nameof(GlassBrush));
        Set(ref _glassBorder, dark ? "#33FFFFFF" : "#66FFFFFF", nameof(GlassBorder));
        Set(ref _frozenBrush, ColorText.Rgb(ui.PanelTextRgb, "#FF228B22"), nameof(FrozenBrush));
        Set(ref _cleanBrush, dark ? "#FFE8EAED" : "#FF111111", nameof(CleanBrush));
        Set(ref _rawBrush, ColorText.Raw(ui.PanelRawTextRgb, dark), nameof(RawBrush));
        Set(ref _hintBrush, ColorText.Hint(ui.PanelHintTextRgb, dark), nameof(HintBrush));
        Set(ref _lowConfBrush, ColorText.Rgb(ui.PanelLowConfRgb, "#FFDC3535"), nameof(LowConfBrush));
        Set(ref _dangerBrush, _lowConfBrush, nameof(DangerBrush));
        Set(ref _pageBrush, dark ? "#FF0E1420" : "#FFF4F6F9", nameof(PageBrush));
        Set(ref _navBrush, dark ? "#FF1A2233" : "#FFF7F9FB", nameof(NavBrush));
        Set(ref _inkBrush, dark ? "#FFE2E8F2" : "#FF1F2733", nameof(InkBrush));
        Set(ref _mutedBrush, dark ? "#FFA7B1C2" : "#FF6B7684", nameof(MutedBrush));
        Set(ref _faintBrush, dark ? "#FF6D7890" : "#FF9AA4B2", nameof(FaintBrush));
        Set(ref _lineBrush, dark ? "#FF2A3346" : "#FFE2E6EC", nameof(LineBrush));
        Set(ref _cardBrush, high ? card : (dark ? "#FF161D2C" : "#FFFFFFFF"), nameof(CardBrush));
        ShellPalette.Apply(dark);
    }

    private void Set(ref string field, string value, string name) => SetField(ref field, value, name);
}

internal static class ColorText
{
    public static bool IsDefaultTint(string? tint) =>
        string.Equals(Normalize(tint), "E6ECEFF5", StringComparison.OrdinalIgnoreCase);

    public static string Tint(string? tint, string fallback)
    {
        var hex = Normalize(tint);
        if (hex.Length == 6)
        {
            hex = "FF" + hex;
        }

        return hex.Length == 8 ? "#" + hex : fallback;
    }

    public static string Rgb(IReadOnlyList<int> rgb, string fallback)
    {
        if (rgb.Count < 3)
        {
            return fallback;
        }

        return Form(255, rgb[0], rgb[1], rgb[2]);
    }

    public static string Raw(IReadOnlyList<int> rgb, bool dark)
    {
        if (dark && rgb.Count >= 3 && rgb[0] == 0 && rgb[1] == 0 && rgb[2] == 0)
        {
            return "#FFE6E8EB";
        }

        return Rgb(rgb, dark ? "#FFE6E8EB" : "#FF000000");
    }

    public static string Hint(IReadOnlyList<int> rgb, bool dark)
    {
        if (dark && rgb.Count >= 3 && rgb[0] + rgb[1] + rgb[2] < 180)
        {
            return "#FFB0B6BE";
        }

        return Rgb(rgb, "#FFA0A0A0");
    }

    private static string Form(int alpha, int red, int green, int blue) =>
        "#"
        + Clamp(alpha).ToString("X2")
        + Clamp(red).ToString("X2")
        + Clamp(green).ToString("X2")
        + Clamp(blue).ToString("X2");

    private static int Clamp(int value) => Math.Clamp(value, 0, 255);

    private static string Normalize(string? tint) =>
        (tint ?? "").Trim().TrimStart('#').ToUpperInvariant();
}
