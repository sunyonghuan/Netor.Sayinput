namespace Netor.Sayinput.Application.Realtime;

/// <summary>
/// 助理启动相关的用户可见文案。中文用户文案只在这里维护，方法体内不得写字面量。
/// </summary>
public static class AssistantSpeechText
{
    /// <summary>助理模式未开启。</summary>
    public const string Disabled = "助理模式未开启";

    /// <summary>未选择实时供应商。</summary>
    public const string NoRealtimeProvider = "未选择实时供应商";

    /// <summary>建连失败（无异常详情时）。</summary>
    public const string ConnectFailed = "实时供应商连接失败";

    /// <summary>上行绑定失败（无异常详情时）。</summary>
    public const string UplinkFailed = "麦克风上行绑定失败";

    /// <summary>建连前会话已被挂断或收尾。</summary>
    public const string ConnectAborted = "会话在连接期间被结束";

    /// <summary>状态机拒绝 CallStartRequested。</summary>
    public const string StartRejectedByStateMachine = "实时会话启动被拒绝";

    /// <summary>当前状态不允许启动；{0} 为状态名。</summary>
    public const string StartRejectedByState = "上一次会话尚未结束（{0}）";


    /// <summary>播报前缀。</summary>
    public const string FailureAnnouncementPrefix = "助理启动失败：";

    /// <summary>把原因与异常详情拼成一句用户文案。</summary>
    public static string WithDetail(string reason, string? detail)
        => string.IsNullOrWhiteSpace(detail) ? reason : reason + "：" + detail;

    /// <summary>失败时的播报文案。</summary>
    public static string FailureAnnouncement(AssistantStartResult result)
        => FailureAnnouncementPrefix + (string.IsNullOrWhiteSpace(result.Reason) ? string.Empty : result.Reason);
}
