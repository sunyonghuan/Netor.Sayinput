using Avalonia.Media;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 品牌色的唯一来源。Arc 的 accent 家族（含主按钮底色、描边、悬停与焦点环）由这个种子派生，
/// 所以 XAML 里不再手写按钮底色：手写底色只能覆盖 Background，主题自带的 BorderBrush 会留着，
/// 于是出现「品牌色底 + 黑边框」这种不属于任何配色体系的按钮（05 §9.1）。
/// </summary>
public static class BrandAccent
{
    /// <summary>品牌主色，等于原型 brand-500。</summary>
    public const string SeedHex = "#14B8A6";

    public static Color Seed => Color.Parse(SeedHex);

    public static string SeedBrush => SeedHex;
}
