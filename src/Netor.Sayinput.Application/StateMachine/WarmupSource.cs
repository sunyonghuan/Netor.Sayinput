namespace Netor.Sayinput.Application.StateMachine;

/// <summary>预热来源，决定 WarmupCompleted 后的去向与副作用。</summary>
internal enum WarmupSource
{
    /// <summary>尚未发起预热。</summary>
    None = 0,

    /// <summary>启动预热：完成后回 Sleeping 待机，不开门控、不播报。</summary>
    Startup = 1,

    /// <summary>按住说话预热：完成后打开 PTT 门控进入 Listening。</summary>
    Ptt = 2,

    /// <summary>语音唤醒预热：完成后播应答进入 Listening。</summary>
    Wake = 3,
}
