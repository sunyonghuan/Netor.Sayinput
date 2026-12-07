namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 助理回复字幕：一次回复中某个输出代次的文字快照或终稿。
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制；会话失效后其迟到字幕应丢弃。</param>
/// <param name="ResponseId">回复标识，Provider 生成的 r + 8 位十进制形式；按序号字符串比较即代次序。</param>
/// <param name="TurnId">输出代次标识，Provider 生成的 t + 8 位十进制形式；一个 turn 仅属一个 response。</param>
/// <param name="Text">字幕文本；非终稿为聚合快照，终稿为完整文本。</param>
/// <param name="IsFinal">是否为终稿；false 表示中间快照，true 表示该 turn 字幕已完成。</param>
/// <param name="At">字幕到达时间。</param>
public sealed record AssistantCaption(
    string SessionId,
    string ResponseId,
    string TurnId,
    string Text,
    bool IsFinal,
    DateTimeOffset At);