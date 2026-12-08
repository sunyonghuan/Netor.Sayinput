using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 助理模式实时双工会话（助理模式实时双工方案 §3.2；realtime 双工协议 v1）。
/// <para>
/// 与听写模式的 <see cref="IStreamingAsrSession"/> 相互独立：持续上行音频、下行音频由 Provider 本地播放，
/// 不经本地 VAD 切句，不打开文字编辑面板，不回填前台输入框。
/// </para>
/// <para>约束（方案 §3.2）：</para>
/// <list type="number">
/// <item><see cref="PushInput"/> 只做格式转换和非阻塞入队；不得等待网络，不得运行 VAD，不得执行工具。</item>
/// <item><see cref="ReadAsync"/> 传递字幕、打断、轮次完成、工具请求、失败与关闭事件；
/// 文字和打断按同一 SessionId/ResponseId/TurnId 关联，工具按 SessionId/ResponseId/CallId 关联；
/// 不要求用户侧转写。</item>
/// <item><see cref="InterruptOutputAsync"/> 仅用于显式请求停止当前输出；收到上游打断事件时不要求再发送取消。
/// 丢弃已失效回复的迟到音频和文字，不关闭会话或清除历史。</item>
/// <item><see cref="HangUpAsync"/> 先使会话失效并关闭上行、停止输出、取消未开始工具，
/// 再由 Provider 回送最小工具结果并按协议收尾；最多等待配置的超时，超时后强制释放资源。</item>
/// <item>工具请求不能由 Provider 子进程直接执行，必须转为 <see cref="RealtimeToolCallEvent"/> 回到
/// Application 执行；主程序返回 <c>AssistantToolResult</c> 后由 Provider 翻译回供应商协议。</item>
/// </list>
/// </summary>
public interface IRealtimeConversationSession : IAsyncDisposable
{
    /// <summary>
    /// <see cref="StartAsync"/> 已调用且会话未关闭；true 时 <see cref="PushInput"/> 的音频会被接受。
    /// </summary>
    bool IsStarted { get; }

    /// <summary>
    /// 会话协商后的音频方向（None / Input / Output / Duplex），由 Provider 能力与打开参数共同决定；
    /// Application 不写 providerId 分支。
    /// </summary>
    AssistantAudioDirection Direction { get; }

    /// <summary>
    /// 建立实时会话：发送 SessionOpen 并等待 Provider 的 Ready；建连超时按协议 Failed 后 Closed。
    /// </summary>
    Task StartAsync(RealtimeSessionOptions options, CancellationToken ct);

    /// <summary>
    /// 推入一段采集音频（float 样本）。非阻塞：仅做格式转换与入队，上行队列满时丢最旧并计数，
    /// 绝不反压采集回调；不做 VAD，不执行工具。
    /// </summary>
    void PushInput(ReadOnlySpan<float> samples, int sampleRate);

    /// <summary>
    /// 下行事件流：字幕、打断、轮次完成、工具请求、失败与关闭；
    /// 以 <see cref="RealtimeClosedEvent"/> 或取消结束。过期代次的迟到事件由实现或上层丢弃。
    /// </summary>
    IAsyncEnumerable<RealtimeEvent> ReadAsync(CancellationToken ct);

    /// <summary>
    /// 显式请求停止当前输出（协议 InterruptOutput）：使当前回复失效、作废当前回复状态；
    /// 输入与上行继续，会话不关闭。收到上游打断事件时无需再调用本方法。
    /// </summary>
    Task InterruptOutputAsync(CancellationToken ct);

    /// <summary>
    /// 会话收尾（主程序执行 hang_up 工具后调用）：先使会话失效并停止输入、输出与未开始工具，
    /// 再按协议等待 Provider 关闭；最多等待配置的超时，超时后强制释放资源。
    /// </summary>
    Task HangUpAsync(CancellationToken ct);
}