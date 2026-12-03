namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 播报门面：排队、合成、播放和回声门控（04 §2.3、03 §13）。
/// <see cref="Enqueue"/> 必须立即返回，不得阻塞调用方。
/// </summary>
public interface ISpeechService
{
    /// <summary>异步播报，立即返回。队列满时丢掉等得最久的一条。</summary>
    void Enqueue(string text, CuePriority priority = CuePriority.Normal);


    /// <summary>
    /// 设置页试听：用给定的语速、音色与后端合成并播放一条，等待它结束。
    /// 语速、音色、后端可能来自尚未保存的草稿，因此不读写任何缓存（<see cref="SynthesisOptions.Cache"/> 为 false）。
    /// <see cref="SynthesisOptions.Backend"/> 为空时用已保存的 <c>speech.backend</c>。
    /// 试听不参与回声抑制：它由用户主动点按触发，不在录音链路上。
    /// 已被保存过的「播报总开关」仍然生效，关掉播报后点试听不应出声。
    /// 返回结果里的后端是实际出声的后端：用户选 Auto 时可能沿合成链降级到别的后端，
    /// 界面必须显示这个真实落点，否则用户不知道自己的选择到底有没有生效。
    /// 没有出声时返回 <see cref="PreviewResult.Silent"/>，界面据此区分“点过了”和“真出声了”。
    /// </summary>
    Task<PreviewResult> PreviewAsync(string text, SynthesisOptions options, CancellationToken cancellationToken);

    /// <summary>播报并等待这一条结束。被挤出队列或被打断时也结束，不抛异常。</summary>
    Task SpeakAsync(string text, CancellationToken cancellationToken);

    /// <summary>后台合成并放入内存缓存，但不播放。</summary>
    Task PreloadAsync(IEnumerable<string> texts, CancellationToken cancellationToken);

    /// <summary>立即停止当前播放并清空等待队列。</summary>
    void CancelAll();

    /// <summary>
    /// 运行时总闸。关闭时立刻停掉当前和排队播报。
    /// 实际会不会出声还要同时看 <c>ttsEnabled</c> 和 <c>speech.enabled</c>。
    /// </summary>
    bool IsEnabled { get; set; }
}
