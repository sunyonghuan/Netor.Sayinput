using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 胶囊的视觉形态，与原型 <c>data-kind</c> 的取值一一对应
/// （<c>idle / warming / listening / ready / thinking / polish / inject / ok / warn / err</c>）。
/// <para>
/// 刻意不新增领域状态：这里只是把既有的 <see cref="AppState"/> 与快照条件翻译成形态，
/// 状态机本身一个字段都不加。翻译规则集中在 <see cref="CapsuleKindMap"/>，可被单元测试锁住。
/// </para>
/// </summary>
public enum CapsuleKind
{
    Idle = 0,
    Warming = 1,
    Listening = 2,
    Transcribing = 3,
    Polishing = 4,
    Injecting = 5,
    Done = 6,
    Warn = 7,
    Failed = 8,

    /// <summary>
    /// 待发送：整理已完成、文字还在缓冲里等用户按发送。
    /// <para>
    /// 必须与 <see cref="Listening"/> 分开：聆听态的圆环在脉动、光晕在外扩，读作「还在采集」；
    /// 待发送是一个静止的「已就绪」，圆环常亮不脉动、不转弧。
    /// 两者共用同一个形态的话，用户看不出「这句已经整理完、可以发了」。
    /// </para>
    /// </summary>
    Ready = 9,
}