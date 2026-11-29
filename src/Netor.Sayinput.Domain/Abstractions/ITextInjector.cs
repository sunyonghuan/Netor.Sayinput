using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

public interface ITextInjector
{
    bool RequiresClipboardForDeferredPaste => false;

    /// <summary>将已由 Application 准备好的文本投递到当前焦点输入框。</summary>
    Task<InjectResult> InjectAsync(
        string text,
        ClipboardWriteReceipt? clipboardReceipt,
        InjectOptions options,
        CancellationToken ct);

    /// <summary>发送回车；调用方必须已经确认文本注入。</summary>
    Task<bool> SendEnterAsync(CancellationToken ct);

    /// <summary>发送 N 次退格（回退用）。</summary>
    Task SendBackspaceAsync(int count, CancellationToken ct);

    /// <summary>点击前台窗口的权限按钮，优先"总是允许"。</summary>
    Task<bool> ClickPermissionButtonAsync(string? windowTitle, CancellationToken ct);
}
