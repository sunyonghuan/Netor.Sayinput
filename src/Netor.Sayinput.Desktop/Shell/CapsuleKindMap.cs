using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 把运行状态翻译成胶囊形态。判断顺序即优先级：
/// 故障 &gt; 降级 &gt; 预热 &gt; 回填 &gt; 整理 &gt; 转写 &gt; 说话 / 已唤醒 &gt; 复制降级 &gt; 告警 &gt; 待发送 &gt; 成功 &gt; 就绪。
/// <para>
/// 「已唤醒」（语音唤醒模式下聆听但没在采集）也按 <c>Listening</c> 画：
/// 原型里表达「我在听」就是那个形态。唤醒前后若都画待机圆环，
/// 用户无法判断唤醒词有没有生效。
/// </para>
/// <para>
/// 「待发送」（<see cref="CapsuleKind.Ready"/>）必须排在 <c>Listening</c> 之后、
/// 「成功」之前：先说在采集就一定是聆听，没在采集但已有终稿才是待发送。
/// 它与「成功」互斥的根据是「手里还有未发出的文字」——
/// 回填成功后缓冲被清空，终稿标志自然为假，回到就绪。
/// </para>
/// <para>
/// 「成功」不来自新状态，而是 <see cref="ShellMotion.NodToken"/> 的增量：
/// 回填结束回到聆听、或缓冲被清空时会 +1，那一刻正好是「已写入 / 已清空」的瞬间。
/// 这样既能给出原型里那个绿色对勾 + 光环爆开的反馈，又不用在状态机里加一个只活 0.9 秒的状态。
/// </para>
/// </summary>
public static class CapsuleKindMap
{
    /// <summary>成功闪一下的时长；超过就回到常规形态，避免对勾长挂。</summary>
    public const double DoneSeconds = 0.9;

    /// <param name="hasFinal">
    /// 缓冲里已经有一份终稿（定稿或手改稿），并且这一轮不在采集与处理中。
    /// 它是「待发送」的唯一判据：只看「有字」不行——转写阶段的未整理原文也算有字，
    /// 那时不该提示可以发送。
    /// </param>
    public static CapsuleKind Resolve(
        AppState status,
        bool speaking,
        bool copiedToClipboard,
        bool hasWarning,
        bool doneActive,
        bool awake = false,
        bool hasFinal = false,
        bool assistantActive = false)
    {
        if (status == AppState.Faulted)
        {
            return CapsuleKind.Failed;
        }

        if (status == AppState.Degraded)
        {
            return CapsuleKind.Failed;
        }

        if (status == AppState.Warming)
        {
            return CapsuleKind.Warming;
        }

        if (status == AppState.Injecting)
        {
            return CapsuleKind.Injecting;
        }

        if (status == AppState.Polishing)
        {
            return CapsuleKind.Polishing;
        }

        if (status == AppState.Transcribing)
        {
            return CapsuleKind.Transcribing;
        }

        // 助手通话中（主状态机停在 Sleeping）也按聆听表现：接通后用户就在和助手对话，
        // 胶囊若仍是待机圆环，用户无法判断通话是否真的建立。
        if (speaking || awake || assistantActive)
        {
            return CapsuleKind.Listening;
        }

        // 复制降级：文本已经进了剪贴板，只是没能自动注入。用告警黄而不是失败红，
        // 因为用户手上确实有内容，红色会让人以为文字丢了。
        if (copiedToClipboard)
        {
            return CapsuleKind.Warn;
        }

        if (hasWarning)
        {
            return CapsuleKind.Warn;
        }

        // 待发送：整理已完成、文字还在缓冲里。圆环静态常亮，不脉动。
        if (hasFinal)
        {
            return CapsuleKind.Ready;
        }

        return doneActive ? CapsuleKind.Done : CapsuleKind.Idle;
    }

    /// <summary>该形态在主色之外是否换成告警 / 失败色。</summary>
    public static CapsuleTone ToneOf(CapsuleKind kind) => kind switch
    {
        CapsuleKind.Warn => CapsuleTone.Warn,
        CapsuleKind.Failed => CapsuleTone.Failed,
        _ => CapsuleTone.Accent,
    };
}

/// <summary>胶囊的色相语义：品牌青 / 告警黄 / 失败红。</summary>
public enum CapsuleTone
{
    Accent = 0,
    Warn = 1,
    Failed = 2,
}
