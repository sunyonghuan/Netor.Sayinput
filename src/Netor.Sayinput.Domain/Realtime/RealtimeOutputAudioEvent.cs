namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 下行音频事件（realtime 双工协议 §4 OutputAudio / §5）：Provider 推送一次回复的裸 PCM 片段。
/// <para>
/// 主程序播放前须校验会话与代次：过期 SessionId、非当前 ResponseId/TurnId 的音频静默丢弃并计数；
/// 打断后迟到的音频不得进入待播队列。
/// </para>
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制。</param>
/// <param name="Chunk">音频片段，含 ResponseId/TurnId、24 kHz PCM S16LE 数据与播放回执用 ChunkId。</param>
public sealed record RealtimeOutputAudioEvent(string SessionId, AssistantAudioChunk Chunk)
    : RealtimeEvent(SessionId);