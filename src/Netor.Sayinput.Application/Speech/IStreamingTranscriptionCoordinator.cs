using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Speech;

/// <summary>
/// PTT 期间边录边推的流式转写协调器（语音识别/策划/02 §4–§5）。
/// <para>
/// 职责有三个，都在 <c>Listening</c> 期间完成，不碰状态机：
/// 按下时开会话并把音频灌进缓存、收到 Partial 时转发草稿、松手时封口并等终稿。
/// 终稿仍然交给原有的 <see cref="Pipeline.TranscriptionPipeline"/> 后续处理
/// （有效字、日韩、置信度、繁简），保证只有一套判定逻辑。
/// </para>
/// <para>
/// 不可流式时整个过程完全跳过，音频照旧走 VAD → 整段转写，即 L0 路径不变（AC-6）。
/// </para>
/// </summary>
public interface IStreamingTranscriptionCoordinator : IStreamingAudioTap
{
    /// <summary>当前是否有活动会话。false 时 <c>Accept</c> 不做事。</summary>
    bool IsActive { get; }

    /// <summary>
    /// 开会话。只有 <see cref="IStreamingAsrSource.CanStream"/> 为真且用户开了「按住即识别」时才真正开；
    /// 返回是否开启。
    /// </summary>
    bool TryStart(string biasContext);

    /// <summary>
    /// 封口并等终稿。返回拼好的整句文本；未开会话、上游无终稿或失败时返回 null，
    /// 调用方据此退回整段转写。
    /// </summary>
    Task<string?> SealAsync(CancellationToken ct);

    /// <summary>丢弃当前会话（取消、闲置、退出）。</summary>
    Task CancelAsync(CancellationToken ct);

    /// <summary>
    /// 暂存一个被流式会话拦下的 VAD 段（语音识别/策划/02 §6.1）。
    /// <para>
    /// 会话成功时这些段是冗余的（音频已经随流推上去了），必须丢掉；
    /// 但在终稿拿不到时它们是唯一的退路——那时 VAD 段早已被跳过，不存就真的没东西可转。
    /// 这就是「先留着、成则弃、败则用」的取舍。
    /// </para>
    /// </summary>
    void HoldSegment(AudioSegment segment);

    /// <summary>
    /// 取走暂存的段并清空。封口失败后由执行器调用，把这段音频走完整段转写。
    /// </summary>
    IReadOnlyList<AudioSegment> TakeHeldSegments();

    /// <summary>
    /// 只清掉面板上的未定稿草稿，不动会话。
    /// 用于终稿被丢弃、命令词命中这类「不会落缓冲」的分支：
    /// <c>TextBufferService.Add</c> 的同锁收尾在这些分支上根本没执行，
    /// 不显式清就会把上一句的草稿一直挂在面板上。
    /// </summary>
    void ClearPreview();
}
