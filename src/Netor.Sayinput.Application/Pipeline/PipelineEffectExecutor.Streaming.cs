using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.Speech;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>
/// 按住说话期间的流式转写（语音识别/策划/02 §4–§6）。
/// <para>
/// 这里只回答三个问题：按下时开不开、松手时怎么收、失败时怎么退。
/// 判定规则（有效字、日韩、置信度、繁简）一律复用 <see cref="TranscriptionPipeline.Evaluate"/>，
/// 拿到文本之后的后半程与整段转写共用同一套事件，因此整理、回填、命令词都只有一份实现。
/// </para>
/// </summary>
public sealed partial class PipelineEffectExecutor
{
    /// <summary>
    /// 封口后本次转移该怎么继续。松手时状态机已经决定了「整理」这个动作，
    /// 流式终稿可能改变它的前提（已经派发了命令），必须显式告知调用方。
    /// </summary>
    private enum StreamOutcome
    {
        /// <summary>没有流式会话，或封口失败：调用方按原路径继续（整理 + 回填）。</summary>
        Fallback,

        /// <summary>终稿已落进缓冲：照常执行整理与回填。</summary>
        Buffered,

        /// <summary>终稿是命令词，动作已派发：原转移里的整理与回填必须全部跳过。</summary>
        CommandDispatched,
    }

    /// <summary>
    /// 进入 Listening 时开会话，但**只对「按住说话」这一路**。
    /// <para>
    /// 会话唯一的收尾点是 <see cref="HandleStreamingAsync"/> 里的松手封口，而唤醒态永远不会有这个事件：
    /// 开了会话就封不了口，VAD 段会被 <see cref="PipelineHostedService"/> 持续拦下暂存，
    /// 文本既不上屏也不落缓冲，表现为彻底静默（语音识别/策划/02 §2）。
    /// 因此唤醒路径不开流式，音频照旧走 VAD → 整段转写、逐句出字。
    /// </para>
    /// <para>
    /// 不可流式（进程内推理、未声明 streaming、子进程未就绪）时同样什么也不做。
    /// </para>
    /// </summary>
    private void StartStreaming(TransitionResult result, PipelineEvent source)
    {
        if (_streaming is null)
        {
            return;
        }

        // 判定集中在 StreamingSessionGate：只有「按住说话」这一路有封口时机。
        if (!StreamingSessionGate.ShouldStart(source, _machine.WarmupSourceKind, result.Next))
        {
            if (result.Next == AppState.Listening)
            {
                // 日志保持英文：服务层的中文字面量要走资源，架构测试会拦（UiTextTests）。
                _logger.LogInformation(
                    "[Executor] Skip streaming session: {Source} has no seal point, fallback to segment transcription",
                    source.GetType().Name);
            }

            return;
        }

        var started = _streaming.TryStart(_transcription.BuildBias());
        _logger.LogInformation("[Executor] StartStreaming → {Started}", started);
    }

    /// <summary>
    /// 封口与丢弃两个钩子。不封口的那次转移直接返回：只有松手才需要终稿，
    /// 取消、休眠、退出都是「这次没说完」，直接丢掉会话，不落缓冲。
    /// </summary>
    private async Task<StreamOutcome> HandleStreamingAsync(
        TransitionResult result,
        PipelineEvent source,
        CancellationToken ct)
    {
        if (source is PttReleasedEvent && result.Next == AppState.Polishing)
        {
            return await SealStreamingAsync(result.Previous, ct).ConfigureAwait(false);
        }

        if (source is PttCancelledEvent or SessionCancelledEvent or IdleTimeoutEvent or QuitRequestedEvent)
        {
            await CancelStreamingAsync(ct).ConfigureAwait(false);
        }

        return StreamOutcome.Fallback;
    }

    /// <summary>
    /// 松手时封口，并把终稿交给与整段转写相同的后半程。
    /// <para>
    /// 必须在效果循环之前调用：松手那次转移带的是 <see cref="RunPolishEffect"/>，
    /// 而整理读的是缓冲；终稿晚上一步，整理就是对着上一轮的文本在做。
    /// </para>
    /// </summary>
    private async Task<StreamOutcome> SealStreamingAsync(AppState previous, CancellationToken ct)
    {
        if (_streaming is null || !_streaming.IsActive)
        {
            return StreamOutcome.Fallback;
        }

        string? raw;
        try
        {
            raw = await _streaming.SealAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 封口失败不往状态机抛：抛了会走通用的 TranscriptionFailed 分支，
            // 用户看到「转写引擎出错」，而实际上整段转写还能把这句话救回来。
            _logger.LogWarning(ex, "[Executor] 流式封口失败，退回整段转写");
            raw = null;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            await ReplayHeldSegmentsAsync(ct).ConfigureAwait(false);
            return StreamOutcome.Fallback;
        }

        return await HandleStreamingResultAsync(raw, previous, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 流式没拿到可用终稿时，把被拦下的 VAD 段逐段走整段转写。
    /// <para>
    /// 这些段在 <see cref="PipelineHostedService"/> 里被拦下（否则同一句会被算两遍），
    /// 不在这里补做就等于整句话丢掉。必须在这里直接做，而不是重新投
    /// <see cref="SegmentReadyEvent"/>：此刻状态已经是 Polishing，投回去只会进延迟队列，
    /// 要等下一次转写才被取出，文本会落到不相干的时刻。
    /// </para>
    /// <para>
    /// 逐段串行：一次按压通常只有一两段，串行能保证缓冲里的顺序与说话顺序一致。
    /// </para>
    /// </summary>
    private async Task ReplayHeldSegmentsAsync(CancellationToken ct)
    {
        if (_streaming is null)
        {
            return;
        }

        var held = _streaming.TakeHeldSegments();
        if (held.Count == 0)
        {
            _logger.LogInformation("[Executor] 流式无终稿且无暂存段，本轮无文本");
            return;
        }

        _logger.LogInformation("[Executor] 流式无终稿，回放 {Count} 个暂存段走整段转写", held.Count);
        foreach (var segment in held)
        {
            await TranscribeAsync(segment, AppState.Listening, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 把流式终稿走完与整段转写相同的后半程：判定、命令词、落缓冲。
    /// </summary>
    private async Task<StreamOutcome> HandleStreamingResultAsync(
        string raw,
        AppState previous,
        CancellationToken ct)
    {
        // 真实耗时对面板没有意义：这里不是一次引擎调用的时长，而是整段说话的时长。
        // 传 0 让统计保持「未知」，不要编一个数字出来。
        var outcome = _transcription.Evaluate(raw, null, 0, previous);
        if (outcome is TranscriptionOutcome.Dropped dropped)
        {
            _logger.LogWarning("[Executor] 流式终稿被丢弃：{Reason} / {Detail}", dropped.Reason, dropped.Detail);
            // 丢弃分支不落缓冲，<c>TextBufferService.Add</c> 那条「同锁清草稿」不会执行，必须显式收尾。
            _streaming?.ClearPreview();
            Post(new TranscriptionFailedEvent(dropped.Reason.ToString(), dropped.Detail));

            // 上游给了文本但被判掉（多半是没识别出有效字），换整段转写重试一次意义不大：
            // 同一段音频、同一个供应商，多半还是同一句废话。直接按失败提示收尾，不重复计费。
            _streaming?.TakeHeldSegments();
            return StreamOutcome.Fallback;
        }

        var success = (TranscriptionOutcome.Success)outcome;
        var text = success.Result.Text;
        _logger.LogInformation("[Executor] 流式终稿：'{Text}'，{Length} 字", text, text.Length);

        if (CommandMatcher.Match(text, _options.Commands) is var command && command != VoiceCommand.None)
        {
            // 与整段转写一致：命令词本身不上屏（CancelSession 除外），动作立即执行。
            _streaming?.ClearPreview();
            if (command != VoiceCommand.CancelSession)
            {
                Post(new TranscriptionSucceededEvent(success.Result, PlaceholderSegment()));
            }

            await DispatchCommandAsync(command, ct).ConfigureAwait(false);
            return StreamOutcome.CommandDispatched;
        }

        // 落缓冲即完成预览收尾：草稿由 TextBufferService.Add 在同一把锁里清掉，
        // 这里不再额外清理，否则会出现「草稿已清、正文未刷」的一帧空白（01 §7.5）。
        _buffer.Add(text);
        Post(new TranscriptionSucceededEvent(success.Result, PlaceholderSegment()));
        return StreamOutcome.Buffered;
    }

    /// <summary>
    /// 取消、休眠、退出：本次没说完，直接丢掉会话，不落缓冲。
    /// </summary>
    private async Task CancelStreamingAsync(CancellationToken ct)
    {
        if (_streaming is null || !_streaming.IsActive)
        {
            return;
        }

        try
        {
            await _streaming.CancelAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Executor] 流式取消失败，忽略");
        }

        _streaming.ClearPreview();
    }

    /// <summary>
    /// 流式终稿没有对应的 VAD 段对象：音频在 Listening 期间就推完了，不走
    /// <see cref="SubmitTranscriptionEffect"/>。<see cref="TranscriptionSucceededEvent"/> 要求一个段，
    /// 这里给零长占位，避免为一条附加路径扩大事件契约。
    /// </summary>
    private AudioSegment PlaceholderSegment() => new()
    {
        Samples = ReadOnlyMemory<float>.Empty,
        SampleRate = _options.Audio.SampleRate,
        CapturedAt = DateTimeOffset.UtcNow,
        VoicedSeconds = 0,
    };
}
