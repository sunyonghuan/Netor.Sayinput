namespace Netor.Sayinput.Desktop.Shell;

/// <summary>主窗口页签标题。文案放在这里，避免写进 ViewModel。</summary>
public static class ShellPages
{
    public const string AutostartWriteFailed = "开机自启未能写入系统。";

    public const string AutostartEnabled = "已写入系统开机自启。";

    public const string AutostartDisabled = "已取消系统开机自启。";

    public const string PolishFailed = "整理失败，已保留原文。";

    public const string PolishTimedOut = "整理超时，已保留原文。请检查网络与线上整理超时设置。";

    /// <summary>退出确认。以前这串文案写成 \uXXXX 转义放在调用点，屏幕上是乱码。</summary>
    public const string QuitConfirm = "退出后会停止听写。确认退出？";

    /// <summary>胶囊右键菜单项。Linux 上托盘不可靠，这条菜单是打开设置与退出的备用入口。</summary>
    public const string MenuSettings = "打开设置";

    public const string MenuSleep = "立即休眠";

    public const string MenuQuit = "退出";

    /// <summary>
    /// 回填失败的原因文案。<paramref name="copied"/> 表示文本已经进系统剪贴板：
    /// 这时用户手里有内容，文案必须告诉他去粘贴，而不是笼统报「发送失败」（用户会以为复制也失败了）。
    /// </summary>
    public static string OutputHint(Netor.Sayinput.Domain.Models.InjectOutcome? failure, bool copied) => failure switch
    {
        null => string.Empty,
        Netor.Sayinput.Domain.Models.InjectOutcome.TargetNotFound or Netor.Sayinput.Domain.Models.InjectOutcome.TargetIsSelf when copied =>
            "找不到目标输入框，文本已复制到剪贴板，请手动粘贴。",
        Netor.Sayinput.Domain.Models.InjectOutcome.TargetNotFound or Netor.Sayinput.Domain.Models.InjectOutcome.TargetIsSelf =>
            "找不到目标输入框，文本也没能复制，请检查剪贴板工具。",
        Netor.Sayinput.Domain.Models.InjectOutcome.DeliveryUnknown =>
            "无法确认是否已发送，请先查看输入框，避免重复粘贴。",
        Netor.Sayinput.Domain.Models.InjectOutcome.ClipboardFailed =>
            "剪贴板不可用，文本没能复制。Linux 需要安装 wl-clipboard 或 xclip。",
        Netor.Sayinput.Domain.Models.InjectOutcome.CancelledBeforeDispatch => "发送已取消。",
        Netor.Sayinput.Domain.Models.InjectOutcome.NothingToSend => "缓冲里没有可发送的文字。",
        Netor.Sayinput.Domain.Models.InjectOutcome.PortalPermissionRequired when copied =>
            "Wayland 需要授权「远程输入」才能自动粘贴。文本已复制到剪贴板，请手动粘贴，或在系统弹窗里允许后重试。",
        Netor.Sayinput.Domain.Models.InjectOutcome.PortalPermissionRequired =>
            "Wayland 需要授权「远程输入」才能自动粘贴；文本也没能复制，请检查剪贴板工具。",
        _ when copied => "自动粘贴不可用，文本已复制到剪贴板，请手动粘贴。",
        _ => "发送失败，请手动复制。",
    };

    /// <summary>
    /// 转写失败原因的中文说明：面板与日志共用一份映射，避免两边措辞不一致。
    /// <para>
    /// <c>NoSpeech</c> 与 <c>EngineError</c> 必须是两句话。「引擎跑完但没认出字」多数是这句话太短或太泥，
    /// 跟模型没加载、供应商报错是两回事；把它们合并成「转写引擎出错」，用户会去重启应用，而真正该做的是再说一遍。
    /// </para>
    /// </summary>
    public static string TranscriptionHint(string? reason, string? detail) => reason switch
    {
        null or "" => string.Empty,
        "LowPeak" => "没检测到有效语音，请靠近麦克风再说一次。",
        "NoSpeech" => "这句没听清，靠近麦克风再说一遍。",
        "NoValidChars" => "这一句没识别出文字。",
        "JapaneseOrKorean" => "识别到日文或韩文，已按设置丢弃。",
        "LowConfidence" => "置信度太低，已丢弃。",
        "EngineError" when detail is { Length: > 0 } => "转写引擎出错：" + FriendlyEngineError(detail),
        "EngineError" => "转写引擎出错，请查看运行日志。",
        _ => "转写失败：" + reason,
    };

    /// <summary>
    /// 把引擎异常拆成用户能看懂的一句。
    /// <para>
    /// 以前直接把 <c>异常类型名: 消息</c> 贴到面板上，用户看到的是
    /// <c>AsrInferenceException: 供应商未能返回识别文本。</c> — 既没法照着做，又把英文类名漏到了界面上。
    /// 这里只翻译已知原因，剩下的一律引导看日志；完整原文仍在日志里，排查不受影响。
    /// </para>
    /// </summary>
    public static string FriendlyEngineError(string detail)
    {
        if (detail.Contains("未配置 API Key", StringComparison.Ordinal))
        {
            return "线上服务还没填 API Key，去设置里补齐，或改用本地模型。";
        }

        if (detail.Contains("超时", StringComparison.Ordinal))
        {
            return "线上服务响应超时，请检查网络后再说一遍。";
        }

        // 鉴权失败与「连不上」必须分开说：前者去改密钥，后者去查网络。
        // 回归背景：握手 401 曾被映射成 1001，文案提示「检查地址、网络或代理」，
        // 实际原因是 API Key 漏了 sk-ws- 前缀，用户照提示排查了半天也查不到。
        if (detail.Contains("鉴权失败", StringComparison.Ordinal))
        {
            return "线上服务说密钥不对，请检查 API Key 是否完整（含前缀）且没有添多余字符。";
        }

        if (detail.Contains("无法连接", StringComparison.Ordinal) || detail.Contains("连接失败", StringComparison.Ordinal))
        {
            return "连不上线上服务，请检查地址、网络或代理设置。";
        }

        if (detail.Contains("还没加载", StringComparison.Ordinal) || detail.Contains("未就绪", StringComparison.Ordinal))
        {
            return "模型还没加载好，等预热完成再说。";
        }

        if (detail.Contains("供应商未能返回识别文本", StringComparison.Ordinal))
        {
            return "线上语音服务这次没返回文字，再说一遍试试。";
        }

        return "请查看运行日志。";
    }

    public static string Theme(bool dark) => dark ? "深色" : "浅色";

    public const string SpeakingPanelStatus = "正在说话…";

    public const string TranscribingPanelStatus = "正在转写…";

    public const string InjectingPanelStatus = "正在回填…";

    public const string PolishingPanelStatus = "正在整理…";

    public static string Panel(bool transcribing, bool hasContent) =>
        transcribing ? "正在整理…" : hasContent ? "缓冲" : "";

    public static string InputMode(bool wake) => wake ? "语音唤醒" : "按住说话";

    public const string WorkModeDictation = "听写";

    public const string WorkModeAssistant = "语音助理";

    public const string WorkModeNotice = "听写把说的话整理成文字填进当前输入框；语音助理会建立实时通话，由模型边听边答。两者共用同一套按键与唤醒词。";

    public const string AssistantUnavailable = "还没有选择实时供应商，选「语音助理」后用不上。到「系统」页的语音供应商里选一个实时供应商。";

    public const string VoiceSwitchHeading = "语音切换";

    public const string VoiceSwitchToAssistant = "听写时说「助手模式」即可进入语音助理；命令词可在下面改。";

    public const string VoiceSwitchBack = "进入助理后，说「挂断」由模型结束通话返回待机。「听写模式」只在提醒态生效，不是助理的退出命令，别指望它把通话挂掉。";

    public static string Title(int index) => index switch
    {
         0 => "模式",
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
         0 => "工作模式（听写 / 语音助理）、听写方式与按键、唤醒词、语音切换命令",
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
