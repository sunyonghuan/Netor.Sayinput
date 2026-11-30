using Avalonia.Controls;
using Avalonia.Platform;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 窗口图标。源文件是 <c>res/icons/app.png</c>，由 Desktop.csproj 以 AvaloniaResource
/// 打进程序集，逻辑路径 <c>/Assets/app.png</c>。程序集名是 Sayinput，故 avares 授权段也随程序集名走，
/// 换名后不需要改这里。
///
/// 图标尚未选定时（仓库里没有 res/icons/app.png）资源不存在，<see cref="Apply"/> 静默跳过，
/// 启动与其余窗口行为不变。
/// </summary>
public static class AppIcon
{
    private static bool _loaded;
    private static WindowIcon? _icon;

    /// <summary>给窗口挂应用图标；无图标资源时什么都不做。</summary>
    public static void Apply(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var icon = Load();
        if (icon is not null)
        {
            window.Icon = icon;
        }
    }

    private static WindowIcon? Load()
    {
        if (_loaded)
        {
            return _icon;
        }

        _loaded = true;

        // avares 的授权段是程序集名，用运行时程序集名而不是硬编码 "Sayinput"，再次改名时无需同步。
        var assembly = typeof(AppIcon).Assembly.GetName().Name;
        var uri = new Uri($"avares://{assembly}/Assets/app.png");
        try
        {
            if (AssetLoader.Exists(uri, null))
            {
                using var stream = AssetLoader.Open(uri, null);
                _icon = new WindowIcon(stream);
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // 资源损坏或平台不支持时按「没有图标」处理，不阻断启动。
            _icon = null;
        }

        return _icon;
    }
}
