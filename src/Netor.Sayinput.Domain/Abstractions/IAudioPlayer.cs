namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 音频播放。播放由应用自己控制起止，便于回声抑制知道何时该静音（04 §2.3、FR-TTS-04）。
/// 被停止时 <see cref="PlayAsync"/> 抛出 <see cref="OperationCanceledException"/>。
/// </summary>
public interface IAudioPlayer : IAsyncDisposable
{
    /// <summary>播放并等待结束。</summary>
    Task PlayAsync(SynthesizedAudio audio, CancellationToken cancellationToken);

    /// <summary>立即停止当前播放。</summary>
    void StopAll();

    /// <summary>当前是否正在播放。</summary>
    bool IsPlaying { get; }
}
