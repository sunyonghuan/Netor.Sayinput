using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Speech;

/// <summary>
/// 「这一轮要不要开流式会话」的唯一判定（语音识别/策划/02 §5.1）。
/// <para>
/// 判定依据是**封口时机的存在性**，不是当前所处状态。会话唯一的收尾点是
/// <c>PttReleasedEvent &amp;&amp; Next == Polishing</c>；唤醒路径没有松手事件，
/// 开了会话就永远封不了口，而 <c>PipelineHostedService</c> 会把每个 VAD 段持续拦下暂存，
/// 文本既不上屏也不落缓冲，表现为彻底静默。
/// </para>
/// <para>
/// 抽成纯函数是为了能被单元测试固定（不变量 7、8）：任何新增开会话的触发点，
/// 都必须能指出对应的 Seal/Cancel 点，否则不得加入。
/// </para>
/// </summary>
internal static class StreamingSessionGate
{
    /// <summary>
    /// 本轮是否应当开启流式会话。
    /// </summary>
    /// <param name="source">触发这次转移的事件。</param>
    /// <param name="warmupSource">状态机记下的预热来源，用于区分 PTT 预热与唤醒预热。</param>
    /// <param name="next">转移后的状态；只有进入 <see cref="AppState.Listening"/> 才可能开会话。</param>
    public static bool ShouldStart(PipelineEvent source, WarmupSource warmupSource, AppState next)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (next != AppState.Listening)
        {
            return false;
        }

        // 按下即开：本次 Listening 一定会有对应的松手封口。
        if (source is PttPressedEvent)
        {
            return true;
        }

        // 预热完成后进 Listening 的分两路：PTT 预热有松手事件，唤醒预热没有。
        return source is WarmupCompletedEvent && warmupSource == WarmupSource.Ptt;
    }
}
