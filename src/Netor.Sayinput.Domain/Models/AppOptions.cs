namespace Netor.Sayinput.Domain.Models;

/// <summary>
/// 应用配置根对象，对应 07 §2.2 的 config.json 顶层结构。
/// 全部子对象带默认值，保证反序列化缺键时仍可用。
/// </summary>
public sealed record AppOptions
{
    public int SchemaVersion { get; init; } = 2;

    // 通用
    public bool Autostart { get; init; }
    public bool TtsEnabled { get; init; } = true;
    public InputMode InputMode { get; init; } = InputMode.PushToTalk;

    // 按住说话
    public PttOptions Ptt { get; init; } = new();

    // 语音唤醒
    public WakeOptions Wake { get; init; } = new();

    // 音频
    public AudioOptions Audio { get; init; } = new();

    // 识别
    public AsrOptions Asr { get; init; } = new();

    // 整理
    public PolishOptions Polish { get; init; } = new();

    // 输出
    public OutputOptions Output { get; init; } = new();

    // 播报
    public SpeechOptions Speech { get; init; } = new();

    // 热词
    public HotwordOptions Hotwords { get; init; } = new();

    // 命令词
    public CommandOptions Commands { get; init; } = new();

    // 界面
    public UiOptions Ui { get; init; } = new();

    // 路径
    public PathOptions Paths { get; init; } = new();

    // 程序更新。默认关闭，不下载模型。
    public UpdateOptions Update { get; init; } = new();

    // 提醒
    public ReminderOptions Reminder { get; init; } = new();

    // 语音供应商选择（05 §7.3、07 §2.2 的 provider 对象）
    public ProviderOptions Provider { get; init; } = new();

    // 助理模式（会话编排，09-配置与槽位契约 §2）
    public AssistantOptions Assistant { get; init; } = new();
}
