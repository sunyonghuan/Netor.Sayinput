namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 助理下行音频片段：一次回复中某个输出代次的裸 PCM 数据。
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制；会话失效后其迟到音频应丢弃。</param>
/// <param name="ResponseId">回复标识，Provider 生成的 r + 8 位十进制形式；非当前回复的音频静默丢弃。</param>
/// <param name="TurnId">输出代次标识，Provider 生成的 t + 8 位十进制形式；打断后失效。</param>
/// <param name="Pcm">裸 PCM S16LE 单声道数据，下行固定 20 ms / 960 字节。</param>
/// <param name="SampleRate">采样率（Hz），下行固定 24000。</param>
/// <param name="ChunkId">片段回执序号，response 内从 0 递增；无片段回执时为 -1。仅用于播放回执，不做排序依据。</param>
public sealed record AssistantAudioChunk(
    string SessionId,
    string ResponseId,
    string TurnId,
    ReadOnlyMemory<byte> Pcm,
    int SampleRate,
    long ChunkId);