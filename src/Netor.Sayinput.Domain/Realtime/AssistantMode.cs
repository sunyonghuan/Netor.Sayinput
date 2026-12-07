namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 实时语音会话的工作模式：决定转写结果的整理与回填行为。
/// </summary>
public enum AssistantMode
{
    /// <summary>听写模式：语音转写并整理成书面语后回填当前输入框。</summary>
    Dictation,

    /// <summary>助理模式：语音作为助理指令处理，不直接回填输入框。</summary>
    Assistant,
}