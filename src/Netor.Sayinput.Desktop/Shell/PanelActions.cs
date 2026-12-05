using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 面板底部动作区（发送 / 整理 / 清空 / 复制）的显隐判据。
/// <para>
/// 判据直接对照原型 <c>docs/界面原型/胶囊与面板动效.html</c> 的连续播放脚本：
/// 那四个按钮只在「整理完成、回到聆听且缓冲有终稿」这一帧出现
/// （<c>setState('ready','none',…)</c>），
/// 说话、转写、整理、回填四个进行中的阶段都不出按钮。
/// </para>
/// <para>
/// 为什么不能只判「手里有字」：说话阶段第一句就出字了，那时点发送毫无意义（这句还没转写完），
/// 而且按钮一出现横隔条就跟着常驻，会把面板底边一直撑高。
/// 为什么也不能判「有内容且不在处理中」：转写刚结束、还没整理的那一段
/// 状态同样是 <c>Listening</c>、缓冲里也确实有字，但那时给出「发送」等于让用户发出口语原文。
/// 所以判据是 <paramref name="hasFinal"/>——本轮已经产出过终稿（定稿或手改稿）。
/// </para>
/// <para>
/// 抽成纯函数是为了能被单元测试直接锁住——这条规则被写错过一次（把「有内容」当成唯一条件），
/// 而它的表现又只在真机连续跑一条完整语音链路时才看得出来。
/// </para>
/// </summary>
public static class PanelActions
{
    /// <summary>
    /// 这三个状态是「这一轮还没结束」：文本还在被改写或正在注入，
    /// 按钮此刻无事可做，也会把正在变化的中间结果当成可发送的终稿。
    /// </summary>
    public static bool IsProcessing(AppState status) =>
        status is AppState.Transcribing or AppState.Polishing or AppState.Injecting;

    /// <summary>
    /// 是否显示动作区。<paramref name="speaking"/> 指正在采集这一句（PTT 按住、或已唤醒后在说话）。
    /// <para>
    /// <paramref name="hasFinal"/> 表示「本轮整理已经产出终稿、文字仍在缓冲里」。
    /// 它是唯一能把「整理完成待发送」与「只转写没整理的聆听」分开的信号，
    /// 两者状态位同为 <c>Listening</c>、<c>hasContent</c> 也同为真。
    /// </para>
    /// </summary>
    public static bool ShouldShow(
        bool hasContent,
        bool editing,
        AppState status,
        bool speaking,
        bool hasFinal = false) =>
        hasContent && hasFinal && !editing && !speaking && !IsProcessing(status);
}
