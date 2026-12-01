using Avalonia.Media;
using Netor.Sayinput.Domain.Providers;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 把 manifest <c>commands[].icon</c> 的允许取值映射到 Arc 内置 Lucide 图形（05 §6.1）。
/// 映射表显式列出，不做反射查名字：AOT 下 <c>GetProperty(string)</c> 不可用，
/// 且白名单本身就在 <see cref="ProviderCommandIcons"/> 里，多写一张表不算重复。
/// </summary>
public static class ProviderCommandGlyphs
{
    /// <summary>取图标名对应的几何；未声明或未知返回 null（界面回退文字按钮）。</summary>
    public static Geometry? Resolve(string? icon) => icon switch
    {
        ProviderCommandIcons.Wifi => ArcIcons.Wifi,
        ProviderCommandIcons.Refresh => ArcIcons.RefreshCw,
        ProviderCommandIcons.Play => ArcIcons.Play,
        ProviderCommandIcons.Download => ArcIcons.Download,
        ProviderCommandIcons.Info => ArcIcons.Info,
        ProviderCommandIcons.Trash => ArcIcons.Trash2,
        _ => null,
    };
}
