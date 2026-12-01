namespace Netor.Sayinput.Domain.Providers;

/// <summary>
/// <c>commands[].icon</c> 的允许取值（05 §6.1）。命令按钮是主程序渲染的，
/// 图标只能从这份固定集合里挑，manifest 不能塞任意名字进来。
/// 缺省表示不画图标、只用文字按钮；非空但不在白名单内属于声明错误，注册时拦住（05 §8 规则 11）。
/// </summary>
public static class ProviderCommandIcons
{
    /// <summary>连接 / 网络探测，用于「测试连接」。</summary>
    public const string Wifi = "wifi";

    /// <summary>刷新 / 重新拉取，用于「拉取模型」「刷新列表」。</summary>
    public const string Refresh = "refresh";

    /// <summary>播放，用于「试听」「试听合成」。</summary>
    public const string Play = "play";

    /// <summary>下载，用于「下载模型」。</summary>
    public const string Download = "download";

    /// <summary>信息，用于「显示环境信息」。</summary>
    public const string Info = "info";

    /// <summary>垃圾桶，用于「清除缓存」一类破坏性操作。</summary>
    public const string Trash = "trash";

    /// <summary>首版允许的图标名集合，序数比较。</summary>
    public static IReadOnlyList<string> Allowed { get; } =
    [
        Wifi,
        Refresh,
        Play,
        Download,
        Info,
        Trash,
    ];

    /// <summary>判断图标名是否在白名单内；null / 空串按「未声明」处理，返回 false。</summary>
    public static bool IsAllowed(string? icon) =>
        !string.IsNullOrWhiteSpace(icon) && Allowed.Contains(icon, StringComparer.Ordinal);
}
