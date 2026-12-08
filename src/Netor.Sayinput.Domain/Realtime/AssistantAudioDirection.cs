namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 助理实时会话的音频方向：描述当前会话协商后的上行输入与 Provider 侧本地播放能力。
/// 下行 PCM 不经 IPC 进入主程序，输出方向仅表示 Provider 是否具备本地播放能力。
/// </summary>
public enum AssistantAudioDirection
{
    /// <summary>无音频：上行输入与 Provider 侧本地播放均不可用。</summary>
    None,

    /// <summary>仅输入：只上行麦克风音频，Provider 不本地播放语音。</summary>
    Input,

    /// <summary>仅输出：Provider 侧本地播放语音，不上行输入；下行 PCM 不进主程序。</summary>
    Output,

    /// <summary>双工：上行输入与 Provider 侧本地播放同时进行。</summary>
    Duplex,
}