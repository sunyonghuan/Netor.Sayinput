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
/// <paramref name="Backend"/> 为单次请求覆盖 <c>speech.backend</c>，试听用它试不同的合成后端；
/// 为空时用已保存的配置值。缓存键也按生效后的后端取值，换后端不会命中旧音频。
/// </summary>
public sealed record SynthesisOptions(
    bool PreferOnline = false,
    string? VoiceName = null,
    double Rate = 1.0,
    bool Cache = true,
    string? Backend = null);

/// <summary>合成结果。数据由播放器解释，合成器不得自行播放。</summary>
public sealed record SynthesizedAudio(ReadOnlyMemory<byte> Data, AudioFormat Format);

/// <summary>合成音频容器。播放器目前只播放 <see cref="WavPcm16"/>。</summary>
public enum AudioFormat
{
    WavPcm16,
    Mp3,
}

/// <summary>
/// 一次试听的结果。<paramref name="Backend"/> 是实际出声的后端名，
/// 不是用户选的选项：选 Auto 而自建服务端不可用时，这里会是真正合成成功的那个后端。
/// 没有出声时后端为空串，界面据此区分“后端失败”和“走到别的后端去了”。
/// </summary>
public sealed record PreviewResult(bool Spoke, string Backend)
{
    /// <summary>没有出声。</summary>
    public static readonly PreviewResult Silent = new(false, string.Empty);
}
