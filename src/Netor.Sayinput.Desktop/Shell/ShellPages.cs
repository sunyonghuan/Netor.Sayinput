namespace Netor.Sayinput.Desktop.Shell;

/// <summary>主窗口页签标题。文案放在这里，避免写进 ViewModel。</summary>
public static class ShellPages
{
    public const string AutostartWriteFailed = "开机自启未能写入系统。";

    public const string AutostartEnabled = "已写入系统开机自启。";

    public const string AutostartDisabled = "已取消系统开机自启。";

    public const string PolishFailed = "整理失败，已保留原文。";

    public const string PolishTimedOut = "整理超时，已保留原文。请检查网络与线上整理超时设置。";

    public static string OutputHint(Netor.Sayinput.Domain.Models.InjectOutcome? failure) => failure switch
    {
        null => string.Empty,
        Netor.Sayinput.Domain.Models.InjectOutcome.TargetNotFound or Netor.Sayinput.Domain.Models.InjectOutcome.TargetIsSelf => "找不到目标输入框，请手动复制。",
        Netor.Sayinput.Domain.Models.InjectOutcome.DeliveryUnknown => "无法确认是否已发送，请先查看输入框，避免重复粘贴。",
        _ => "发送失败，请手动复制。",
    };

    public static string Theme(bool dark) => dark ? "深色" : "浅色";
    public const string SpeakingPanelStatus = "正在说话…";
    public const string TranscribingPanelStatus = "正在转写…";
    public const string InjectingPanelStatus = "正在回填…";
    public const string PolishingPanelStatus = "正在整理…";


    public static string Panel(bool transcribing, bool hasContent) =>
        transcribing ? "正在整理…" : hasContent ? "缓冲" : "";

    public static string InputMode(bool wake) => wake ? "语音唤醒" : "按住说话";

    public static string Title(int index) => index switch
    {
        0 => "输入",
        1 => "音频",
        2 => "整理",
        3 => "输出",
        4 => "播报",
        5 => "热词",
        6 => "提醒",
        7 => "界面",
        8 => "系统",
        9 => "运行环境",
        10 => "历史",
        _ => "关于",
    };

    public static string Hint(int index) => index switch
    {
        0 => "按住说话（PTT）与语音唤醒（Voice Wake）的输入设置",
        1 => "VAD 阈值与静音切句、单句最长",
        2 => "七人格文本整理与置信度过滤",
        3 => "粘贴回填、自动回车与繁简转换",
        4 => "语音反馈与 TTS 降级",
        5 => "术语表、屏幕提词与偏置上限",
        6 => "空闲提醒间隔与催办循环",
        7 => "悬浮胶囊与玻璃面板外观",
        8 => "开机自启与推理后端",
        9 => "模型与组件自检",
        10 => "按天分组的输入历史",
        _ => "版本与说明",
    };
}
