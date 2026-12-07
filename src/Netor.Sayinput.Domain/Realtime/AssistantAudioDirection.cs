namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 助理实时会话的音频方向：描述当前会话协商后的音频输入/输出能力。
/// </summary>
public enum AssistantAudioDirection
{
    /// <summary>无音频：输入与输出均不可用。</summary>
    None,

    /// <summary>仅输入：只上行麦克风音频，无下行播放。</summary>
    Input,

    /// <summary>仅输出：只下行播放音频，不上行输入。</summary>
    Output,

    /// <summary>双工：上行输入与下行输出同时进行。</summary>
    Duplex,
}