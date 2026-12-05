using Netor.Sayinput.Desktop.Controls;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 胶囊时钟接线的回归测试。
/// <para>
/// 这几个断言存在的唯一理由：动效曾经全部失效，而所有既有测试都是绿的。
/// 当时 <c>CapsuleControl</c> 被重写，「推进时间」和「更新形态」拆成两个方法，
/// 但窗口只调了后者，<c>_now</c> 永远是 0。后果是三件看起来无关的事：
/// 待机与所有形态动效停在第一帧、形态切换看不出变化、发送成功后绿对勾永不退场
/// （判据 <c>_now &lt; _doneUntil</c> 恒为真）。
/// </para>
/// <para>
/// 所以这里不测「某个透明度是多少」，只测两件接线事实：
/// 时间会前进，形态会在切换后真正改变。
/// </para>
/// </summary>
[TestClass]
public sealed class CapsuleClockTests
{
    private static void Advance(
        CapsuleControl capsule,
        double seconds,
        AppState status = AppState.Listening,
        bool speaking = false,
        bool copied = false,
        bool warning = false,
        int nodToken = 0,
        bool awake = false,
        bool hasFinal = false) =>
        capsule.Apply(
            seconds,
            status,
            speaking,
            copied,
            warning,
            CapsuleMetrics.BaseBox,
            nodToken,
            0,
            false,
            awake,
            hasFinal);

    /// <summary>
    /// 核心回归：时钟推进后，形态年龄必须跟着时间差增长。
    /// 时钟没接上时它恒为 0，这一条会立刻失败。
    /// </summary>
    [TestMethod]
    public void Apply_Advances_kind_age_so_animations_are_not_frozen()
    {
        var capsule = new CapsuleControl();

        // 先切到一个非初始形态：初始形态本来就是 Idle，不会重新起算年龄。
        Advance(capsule, 10.0, AppState.Transcribing);

        // 切回待机：切换那一帧形态年龄必然是 0，起始时刻重置到 10.25。
        Advance(capsule, 10.25, AppState.Listening);
        Assert.AreEqual(CapsuleKind.Idle, capsule.Kind);
        Assert.AreEqual(0.0, capsule.KindAge, 1e-9);

        // 同一形态再走一帧：年龄必须等于两帧的时间差。
        // 若 _now 没有随 Apply 前进，_kindSince 也不动，这里会停在 0。
        Advance(capsule, 10.5, AppState.Listening);
        Assert.AreEqual(0.25, capsule.KindAge, 1e-9);
    }

    /// <summary>待机是持续动效（点扩成圈 + 内圆呼吸），年龄必须一路增长。</summary>
    [TestMethod]
    public void Idle_animations_progress_over_time()
    {
        var capsule = new CapsuleControl();

        Advance(capsule, 0, AppState.Listening);
        Assert.AreEqual(CapsuleKind.Idle, capsule.Kind);

        Advance(capsule, 2.0, AppState.Listening);

        Assert.AreEqual(2.0, capsule.KindAge, 1e-9);
    }

    /// <summary>
    /// 真正交付绘制的参数必须随时间不同：只验证年龄增长还不够，
    /// 万一 Frame 没把年龄用上，画面仍然是静止的。
    /// </summary>
    [TestMethod]
    public void Frame_changes_over_time_so_rendering_is_not_static()
    {
        var capsule = new CapsuleControl();

        // 待机：点扩成圈 + 内圆呼吸，两个采样点必须给出不同参数。
        Advance(capsule, 0, AppState.Listening);
        var first = capsule.Frame;

        Advance(capsule, 0.9, AppState.Listening);
        var second = capsule.Frame;

        Assert.AreNotEqual(first.CoreScale, second.CoreScale, 1e-6);

        // 转写：缺口弧必须真的转起来。
        Advance(capsule, 1.0, AppState.Transcribing);
        var spinA = capsule.Frame.ArcRotation;

        Advance(capsule, 1.2, AppState.Transcribing);
        var spinB = capsule.Frame.ArcRotation;

        Assert.AreNotEqual(spinA, spinB, 1e-6);
    }

    /// <summary>形态切换后，新形态的动效要从 0 起算，不继承上一段的进度。</summary>
    [TestMethod]
    public void Kind_switches_and_age_restarts_for_the_new_kind()
    {
        var capsule = new CapsuleControl();

        Advance(capsule, 0, AppState.Transcribing);
        Assert.AreEqual(CapsuleKind.Transcribing, capsule.Kind);

        Advance(capsule, 1.5, AppState.Transcribing);
        Assert.AreEqual(1.5, capsule.KindAge, 1e-9);

        Advance(capsule, 2.0, AppState.Polishing);

        Assert.AreEqual(CapsuleKind.Polishing, capsule.Kind);
        Assert.AreEqual(0.0, capsule.KindAge, 1e-9);
    }

    /// <summary>发送完成后绿对勾必须退场，回到就绪——这是「状态没恢复」的直接回归。</summary>
    [TestMethod]
    public void Done_flash_ends_so_capsule_recovers_after_send()
    {
        var capsule = new CapsuleControl();

        // 发送完成：缓冲被清空，NodToken +1。
        Advance(capsule, 0, AppState.Listening, nodToken: 0);
        Advance(capsule, 0.1, AppState.Listening, nodToken: 1);
        Assert.AreEqual(CapsuleKind.Done, capsule.Kind);

        // 0.9 秒内仍是绿对勾。
        Advance(capsule, 0.5, AppState.Listening, nodToken: 1);
        Assert.AreEqual(CapsuleKind.Done, capsule.Kind);

        // 超过 DoneSeconds 必须退回就绪。
        Advance(capsule, 1.2, AppState.Listening, nodToken: 1);
        Assert.AreEqual(CapsuleKind.Idle, capsule.Kind);
    }

    /// <summary>失败优先：成功的闪光不能把失败态盖成对勾。</summary>
    [TestMethod]
    public void Done_is_suppressed_while_failed_so_failure_is_not_disguised()
    {
        var capsule = new CapsuleControl();

        Advance(capsule, 0, AppState.Listening, nodToken: 0);
        Advance(capsule, 0.1, AppState.Faulted, nodToken: 1);

        Assert.AreEqual(CapsuleKind.Failed, capsule.Kind);
    }

    /// <summary>
    /// 成功闪光不得盖掉「正在干活」的形态：发送后 0.9 秒内又按下 PTT，
    /// 必须立刻看到聆听，而不是停在绿对勾。
    /// </summary>
    [TestMethod]
    public void Done_does_not_mask_active_states()
    {
        var capsule = new CapsuleControl();

        Advance(capsule, 0, AppState.Listening, nodToken: 0);
        Advance(capsule, 0.1, AppState.Listening, nodToken: 1);
        Assert.AreEqual(CapsuleKind.Done, capsule.Kind);

        // 还在 0.9 秒窗口内，但用户已经开始说话了。
        Advance(capsule, 0.2, AppState.Listening, speaking: true, nodToken: 1);

        Assert.AreEqual(CapsuleKind.Listening, capsule.Kind);
    }

    /// <summary>待发送可进入，且文字被发走后要回到就绪。</summary>
    [TestMethod]
    public void Ready_kind_is_reachable_and_returns_to_idle_when_text_leaves()
    {
        var capsule = new CapsuleControl();

        Advance(capsule, 0, AppState.Listening, awake: true, hasFinal: true);
        Advance(capsule, 0.2, AppState.Listening, awake: false, hasFinal: true);
        Assert.AreEqual(CapsuleKind.Ready, capsule.Kind);

        Advance(capsule, 0.3, AppState.Listening, awake: false, hasFinal: false);
        Assert.AreEqual(CapsuleKind.Idle, capsule.Kind);
    }
}
