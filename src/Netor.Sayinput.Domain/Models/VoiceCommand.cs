namespace Netor.Sayinput.Domain.Models;

/// <summary>整句命令；None 表示按正文处理（03 §11）。</summary>
public enum VoiceCommand
{
    None = 0,
    Send,
    ConfirmDialog,
    Polish,
    Sleep,
    Quit,
    ToDictation,
    ToAssistant,
    Undo,
    Backspace,
    Clear,
    CancelSession,
}
