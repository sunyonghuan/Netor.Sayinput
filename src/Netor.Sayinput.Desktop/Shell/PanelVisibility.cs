namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 玻璃面板与悬浮胶囊的显隐判据。抽成纯函数是为了能被单元测试直接锁住：
/// 这条判据一旦把「语音唤醒模式下的常驻聆听」算成「正在采集」，面板就会从开机起永久占屏，
/// 并把胶囊顶掉——而胶囊是打开设置与退出的入口，用户会以为程序卡死、无法退出。
/// </summary>
public static class PanelVisibility
{
    /// <summary>面板是否显示。只看手里有内容、正在处理一次、或有需要看的失败提示。</summary>
    public static bool ShouldShowPanel(bool panelEnabled, bool dismissed, bool hasContent, bool capturing, bool hasFailure) =>
        panelEnabled && !dismissed && (hasContent || capturing || hasFailure);

    /// <summary>胶囊是否显示。与面板互斥，但必须按「面板真的在显示」判定。</summary>
    public static bool ShouldShowCapsule(bool overlayEnabled, bool panelVisible) =>
        overlayEnabled && !panelVisible;
}
