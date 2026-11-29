namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// MP3 到 WAV（PCM16）转码。TTS 接口偶发返回 MP3 时使用（策划 03 §FR-VOICECACHE-03）。
/// 平台不支持或转码失败返回 null，不抛异常；取消时抛出 <see cref="OperationCanceledException"/>。
/// </summary>
public interface IMp3ToWavTranscoder
{
    /// <summary>把 MP3 字节转成 16kHz 单声道 PCM16 标准 WAV 字节。失败返回 null。</summary>
    Task<byte[]?> TranscodeAsync(ReadOnlyMemory<byte> mp3, CancellationToken cancellationToken);
}
