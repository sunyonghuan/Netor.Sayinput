using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 玻璃面板与悬浮胶囊的显隐判据。抽成纯函数是为了能被单元测试直接锁住。
/// <para>
/// 面板判据：手里有内容、正在处理一次、有需要看的失败提示，或刚被语音唤醒。
/// 曾经的教训是把「语音唤醒模式下的常驻聆听」算成「正在采集」，面板就会从开机起永久占屏。
/// 那条担心现在不成立：语音唤醒模式下「等唤醒词」是 <c>Sleeping</c>，
/// <c>Listening</c> 只出现在唤醒之后，并在空闲超时或一次处理后回到 <c>Sleeping</c>。
/// 所以 <c>awake</c> 是一个有起点也有终点的区间，不是常驻态。
/// </para>
/// <para>
/// 胶囊判据：只跟「悬浮界面开关」有关，不再与面板互斥。
/// 原型（<c>docs/界面原型/胶囊与面板动效.html</c>）里胶囊与面板是同时可见的：面板从胶囊正上方长出来。
/// 互斥的旧规则原本是为了防止「面板顶掉胶囊，导致打开设置与退出的入口消失」——
/// 现在胶囊不再被面板挤掉，这个担心自然不存在，所以直接把规则简化成常显。
/// </para>
/// </summary>
public static class PanelVisibility
{
    /// <summary>
    /// 面板是否显示。
    /// <paramref name="awake"/> 表示语音唤醒模式下已被唤醒词点醒、还在等用户开口：
    /// 这时必须把面板弹出来。否则用户说完唤醒词，屏幕上除了胶囊换个形态毫无变化，
    /// 不知道是否真的醒了，也不知道接下来该对着哪儿说话。
    /// </summary>
    public static bool ShouldShowPanel(
        bool panelEnabled,
        bool dismissed,
        bool hasContent,
        bool capturing,
        bool hasFailure,
        bool awake = false) =>
        panelEnabled && !dismissed && (hasContent || capturing || hasFailure || awake);

    /// <summary>胶囊是否显示。与面板无关：面板长在胶囊上方，两者同时可见。</summary>
    public static bool ShouldShowCapsule(bool overlayEnabled) => overlayEnabled;

    /// <summary>
    /// 语音唤醒模式下「已被唤醒词点醒、还没开口」。
    /// <para>
    /// 这个判据决定了胶囊形态、面板色调和面板显隐三处，所以单独抽出来锁住：
    /// 它依赖 <paramref name="speaking"/>，而状态位不会因开口而变化（仍是 Listening），
    /// 只跟状态走的话，一开口就不再算「已唤醒」，但状态位变不了，通知也随之丢失。
    /// </para>
    /// <para>
    /// 三个条件缺一不可：
    /// 状态是 Listening（等唤醒词是 Sleeping，不能算）、当前没在采集（开口后交给说话态）、
    /// 输入模式确实是语音唤醒（PTT 模式下 Listening 就意味着按住说话，不能走这条）。
    /// </para>
    /// <para>
    /// 助手通话是另一条独立的来源：通话由助手状态机管理，主状态机停在 <c>Sleeping</c>，
    /// 上面三个条件永远不成立，胶囊就看不到「正在通话」。所以把「助手通话中」作为并列输入直接并入，
    /// 它有自己的起点（接通）与终点（挂断），同样不是常驻态。
    /// </para>
    /// </summary>
    public static bool IsAwake(AppState status, bool speaking, InputMode mode, bool assistantActive = false) =>
        (status == AppState.Listening && !speaking && mode == InputMode.VoiceWake) || assistantActive;
}
