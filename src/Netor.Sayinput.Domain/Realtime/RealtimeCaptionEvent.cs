namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// AI 回复字幕事件（realtime 双工协议 §4 Caption / §5）：Provider 推送回复文字的快照或终稿。
/// <para>
/// 字幕与同 SessionId/ResponseId/TurnId 的音频关联；打断后停止更新旧回复，迟到字幕丢弃。
/// 没有字幕不影响音频播放，主程序不另做转写。
/// </para>
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制。</param>
/// <param name="Caption">字幕内容，含 ResponseId/TurnId、文本、是否终稿与到达时间。</param>
public sealed record RealtimeCaptionEvent(string SessionId, AssistantCaption Caption)
    : RealtimeEvent(SessionId);