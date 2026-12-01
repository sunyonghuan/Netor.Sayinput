using Avalonia;
using Netor.Sayinput.Desktop.Settings;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 设置保存成功的轻提示：只报「保存成功」，停留 2 秒。
/// 走 Arc 的 Toast（窗口浮层自动建栈），不再占用页脚那行小字。
/// </summary>
public static class SaveToast
{
    /// <summary>提示停留时间。保存属于即时反馈，2 秒够读又不挡视线。</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(2);

    /// <summary>固定 id：同一窗口连续保存只留一条，新的一次原地替换而不是往上叠。</summary>
    private const string ToastId = "settings-save";

    /// <summary>在 <paramref name="owner"/> 所在窗口弹出一条成功提示。</summary>
    public static void Show(Visual owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        Toast.Show(owner, SettingLabels.SaveSucceededTitle, ToastKind.Success, duration: Duration, id: ToastId);
    }
}
