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
    /// 设置页试听：用给定的语速与音色合成并播放一条，等待它结束。
    /// 语速、音色可能来自尚未保存的草稿，因此不读写任何缓存（<see cref="SynthesisOptions.Cache"/> 为 false）。
    /// 试听不参与回声抑制：它由用户主动点按触发，不在录音链路上。
    /// 已被保存过的「播报总开关」仍然生效——关掉播报后点试听不应出声。
    /// 返回 false 表示这次没出声（播报关闭、无可用后端、音频格式不可播或被取消），
    /// 界面必须能区分“点过了”和“真出声了”，否则用户分不清是自己没开音量还是后端挂了。
    /// </summary>
    Task<bool> PreviewAsync(string text, SynthesisOptions options, CancellationToken cancellationToken);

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
