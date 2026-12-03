namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 语音合成。只负责把文字变成音频数据，不负责播放（04 §2.3、FR-TTS-04）。
/// 失败返回 null，不抛异常；取消时抛出 <see cref="OperationCanceledException"/>。
/// </summary>
public interface ISpeechSynthesizer
{
    /// <summary>合成到音频数据。</summary>
    Task<SynthesizedAudio?> SynthesizeAsync(
        string text,
        SynthesisOptions options,
        CancellationToken cancellationToken);

    /// <summary>最近一次成功的后端名。还没有成功过时为 <c>None</c>。</summary>
    string ActiveBackend { get; }
}

/// <summary>
/// 单次合成的声音参数。语速 1 为正常。
/// <paramref name="Cache"/> 为 false 时不读也不写磁盘与内存缓存：
/// 设置页试听用的是未保存草稿，写进缓存会挤掉真正的提示音。
/// </summary>
public sealed record SynthesisOptions(
    bool PreferOnline = false,
    string? VoiceName = null,
    double Rate = 1.0,
    bool Cache = true);

/// <summary>合成结果。数据由播放器解释，合成器不得自行播放。</summary>
public sealed record SynthesizedAudio(ReadOnlyMemory<byte> Data, AudioFormat Format);

/// <summary>合成音频容器。播放器目前只播放 <see cref="WavPcm16"/>。</summary>
public enum AudioFormat
{
    WavPcm16,
    Mp3,
}
