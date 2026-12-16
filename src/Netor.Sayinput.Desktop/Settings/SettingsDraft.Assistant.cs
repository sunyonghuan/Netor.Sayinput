using Netor.Sayinput.Desktop.Mvvm;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 设置草稿的助理模式部分（9b 第 1 批）。单独成文件是因为 <c>SettingsDraft.cs</c> 已接近 400 行上限。
/// </summary>
public sealed partial class SettingsDraft
{
    private bool _assistantEnabled;
    private int _assistantHangUpTimeoutMs = 6000;
    private int _assistantIdleHangUpSeconds = 30;
    private bool _assistantAllowDictationFallback = true;
    private int _workModeIndex;
    private string _toAssistantWordsText = "";

    /// <summary>
    /// 是否启用助理模式。默认关闭。
    /// <para>对应 JSON 键：<c>assistant.enabled</c>。</para>
    /// <para>与 <see cref="WorkModeIndex"/> 是同一配置键的两种表达，写任一属性同步另一属性。</para>
    /// </summary>
    public bool AssistantEnabled
    {
        get => _assistantEnabled;
        set
        {
            if (!SetField(ref _assistantEnabled, value))
            {
                return;
            }

            _workModeIndex = value ? 1 : 0;
            OnPropertyChanged(nameof(WorkModeIndex));
            OnPropertyChanged(nameof(IsDictationMode));
            OnPropertyChanged(nameof(IsAssistantMode));
        }
    }

    /// <summary>
    /// 工作模式：0 = 听写，1 = 语音助理。与 <see cref="AssistantEnabled"/> 是同一个配置键的两种表达，
    /// 双向同步，避免界面上的模式选择与 assistant.enabled 不一致。
    /// </summary>
    public int WorkModeIndex
    {
        get => _workModeIndex;
        set
        {
            if (!SetField(ref _workModeIndex, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsDictationMode));
            OnPropertyChanged(nameof(IsAssistantMode));
            if (_assistantEnabled != (value == 1))
            {
                _assistantEnabled = value == 1;
                OnPropertyChanged(nameof(AssistantEnabled));
            }
        }
    }

    /// <summary>听写模式（按住说话或语音唤醒之后仍然听写）。</summary>
    public bool IsDictationMode => _workModeIndex == 0;

    /// <summary>语音助理模式：唤醒词与「助手模式」命令都进入实时会话。</summary>
    public bool IsAssistantMode => _workModeIndex == 1;

    /// <summary>
    /// 「进入助理」命令词编辑框文本，以逗号分隔。
    /// <para>对应 JSON 键：<c>commands.toAssistant</c>。</para>
    /// </summary>
    public string ToAssistantWordsText
    {
        get => _toAssistantWordsText;
        set => SetField(ref _toAssistantWordsText, value ?? "");
    }

    /// <summary>
    /// 助理挂断收尾等待超时（毫秒）。默认 6000。
    /// <para>
    /// 对应 JSON 键：<c>assistant.hangUpTimeoutMs</c>。
    /// 写回配置时经 <see cref="ClampHangUpTimeoutMs"/> 限制在 1000–60000（契约 U5 建议区间）。
    /// </para>
    /// </summary>
    public int AssistantHangUpTimeoutMs
    {
        get => _assistantHangUpTimeoutMs;
        set => SetField(ref _assistantHangUpTimeoutMs, value);
    }

    /// <summary>
    /// 空闲自动挂断（秒）：助理会话中既没有用户语音、模型也未回复的连续秒数，达到即自动挂断。默认 30。
    /// <para>对应 JSON 键：<c>assistant.idleHangUpSeconds</c>。写回配置时经 <see cref="ClampIdleHangUpSeconds"/> 夹在 5–600。</para>
    /// </summary>
    public int AssistantIdleHangUpSeconds
    {
        get => _assistantIdleHangUpSeconds;
        set => SetField(ref _assistantIdleHangUpSeconds, value);
    }

    /// <summary>
    /// 助理模式不可用时是否回落到普通听写。默认开启。
    /// <para>对应 JSON 键：<c>assistant.allowDictationFallback</c>。</para>
    /// </summary>
    public bool AssistantAllowDictationFallback
    {
        get => _assistantAllowDictationFallback;
        set => SetField(ref _assistantAllowDictationFallback, value);
    }

    /// <summary>
    /// 把挂断收尾超时限制在 1000–60000 毫秒：小于 1000 取 1000，大于 60000 取 60000，其余原样返回。
    /// </summary>
    /// <param name="value">待限制的挂断收尾超时值（毫秒）。</param>
    /// <returns>限制后的挂断收尾超时值（毫秒）。</returns>
    internal static int ClampHangUpTimeoutMs(int value) => value < 1000 ? 1000 : (value > 60000 ? 60000 : value);

    /// <summary>把空闲自动挂断秒数限制在 5–600：小于 5 取 5，大于 600 取 600，其余原样返回。</summary>
    /// <param name="value">待限制的空闲秒数。</param>
    /// <returns>限制后的空闲秒数。</returns>
    internal static int ClampIdleHangUpSeconds(int value) => value < 5 ? 5 : (value > 600 ? 600 : value);
}