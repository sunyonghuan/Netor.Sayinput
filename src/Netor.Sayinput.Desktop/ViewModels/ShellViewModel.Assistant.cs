using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 助手回复字幕在玻璃面板上的展示（「助手对话时玻璃面板不显示 AI 回复文字」缺陷）。
/// <para>
/// 根因：编排器收到 <see cref="RealtimeCaptionEvent"/> 后只计数不转发，文字从未到达 UI 层。
/// 这里是字幕的落点：<see cref="OnAssistantCaption"/> 由组合根接到编排器的 <c>OnCaption</c>，
/// 在 Provider 读取循环线程上被调用，所以只做「写一个最新快照」这一件事，不碰通知；
/// 真正的属性变更与通知统一在 <see cref="Tick"/> 的 <c>SyncAssistantCaption</c> 里按帧同步。
/// </para>
/// <para>
/// 展示语义：同一回合内按到达顺序覆盖（Provider 的非终稿是聚合快照，终稿替换为完整文本）；
/// 回合（<see cref="AssistantCaption.TurnId"/>）一变就丢弃上一回合草稿，从新文字重新开始；
/// 通话结束（回到等待唤醒）清空。字幕不进听写缓冲、不可编辑、不参与发送与回填。
/// </para>
/// </summary>
public sealed partial class ShellViewModel
{
    private string _assistantCaptionText = string.Empty;
    private bool _assistantCaptionVisible;
    private string _assistantCaptionTurn = string.Empty;

    // 跨线程交接：写方是 Provider 读取循环线程，读方是 UI Tick。
    private AssistantCaption? _pendingCaption;

    /// <summary>
    /// 助手回复的字幕文字：当前回合的最新快照；没有可显示的字幕时为空串。
    /// 不随通话结束保留——会话回到等待唤醒即清空。
    /// </summary>
    public string AssistantCaptionText => _assistantCaptionText;

    /// <summary>面板上是否有助手字幕可显示。与 <see cref="AssistantCaptionText"/> 同步通知。</summary>
    public bool IsAssistantCaptionVisible => _assistantCaptionVisible;

    /// <summary>
    /// 编排器 <c>OnCaption</c> 的接缝：记录最新一条字幕，立即返回；下一帧由 <see cref="Tick"/> 上屏。
    /// 这里不抛异常：编排器已对回调做了兜底，这里再抛只会被记成错误日志。
    /// </summary>
    public Task OnAssistantCaption(AssistantCaption caption)
    {
        ArgumentNullException.ThrowIfNull(caption);
        Volatile.Write(ref _pendingCaption, caption);
        return Task.CompletedTask;
    }

    /// <summary>
    /// 把最新一条字幕同步到 <see cref="AssistantCaptionText"/>：回合变化时先清空上一回合草稿，
    /// 再按快照覆盖。只在值变化时通知，避免每帧广播。
    /// </summary>
    private void SyncAssistantCaption()
    {
        var caption = Volatile.Read(ref _pendingCaption);
        if (caption is null)
        {
            return;
        }

        // 只消费一次：同一快照不会在后续每帧重复触发通知。
        Volatile.Write(ref _pendingCaption, null);

        if (!IsAssistantCallActive)
        {
            ClearAssistantCaption();
            return;
        }

        var turn = caption.TurnId ?? string.Empty;
        if (!string.Equals(turn, _assistantCaptionTurn, StringComparison.Ordinal))
        {
            // 新回合：上一回合的草稿不累积，从这一条重新开始。
            _assistantCaptionTurn = turn;
            _assistantCaptionText = string.Empty;
        }

        var text = caption.Text ?? string.Empty;
        if (string.Equals(text, _assistantCaptionText, StringComparison.Ordinal))
        {
            return;
        }

        _assistantCaptionText = text;
        _assistantCaptionVisible = text.Length > 0;
        OnPropertyChanged(nameof(AssistantCaptionText));
        OnPropertyChanged(nameof(IsAssistantCaptionVisible));
        OnPropertyChanged(nameof(IsPanelVisible));
    }

    /// <summary>
    /// 通话结束（<see cref="IsAssistantCallActive"/> 下降沿）清空字幕：挂断后玻璃里不能还挂着上一轮回复。
    /// </summary>
    private void SyncAssistantCaptionExit()
    {
        if (IsAssistantCallActive)
        {
            return;
        }

        Volatile.Write(ref _pendingCaption, null);
        ClearAssistantCaption();
    }

    private void ClearAssistantCaption()
    {
        var hadText = _assistantCaptionText.Length > 0;
        var wasVisible = _assistantCaptionVisible;
        _assistantCaptionText = string.Empty;
        _assistantCaptionVisible = false;
        _assistantCaptionTurn = string.Empty;
        if (!hadText && !wasVisible)
        {
            return;
        }

        OnPropertyChanged(nameof(AssistantCaptionText));
        OnPropertyChanged(nameof(IsAssistantCaptionVisible));
        OnPropertyChanged(nameof(IsPanelVisible));
    }
}
