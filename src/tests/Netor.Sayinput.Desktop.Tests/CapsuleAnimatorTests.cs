using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 动效数值：把原型 CSS 的关键帧翻译成函数后，必须守住几条与用户感知直接相关的性质。
/// 这些断言不是「实现细节」，而是原型的意图：光环要真的从中心扩散、横隔条要等按钮先出来、
/// 减少动画时不能把信息也一起删掉。
/// <para>
/// 基准全部来自 <c>docs/界面原型/胶囊与面板动效.html</c>：每条断言旁都标明对应行，
/// 原型改了就要回来改这里，不能反过来让实现去迁就测试。
/// </para>
/// </summary>
[TestClass]
public sealed class CapsuleAnimatorTests
{
    [TestMethod]
    public void 待机波纹从中心扩散到边缘()
    {
        // 原型 ringRise：0% transform:scale(.2)，100% 到 1，延迟 .9 秒起步。
        var start = CapsuleAnimator.Frame(CapsuleKind.Idle, 0.95, 0.95, reduceMotion: false, level: 0);
        var late = CapsuleAnimator.Frame(CapsuleKind.Idle, 3.4, 3.4, reduceMotion: false, level: 0);

        Assert.IsTrue(start.RingScale < 0.3, "起点必须很小，否则读不出「从中心扩散」");
        Assert.IsTrue(late.RingScale > 0.9, "到周期末必须接近满尺寸");
    }

    [TestMethod]
    public void 待机波纹一个周期后归零()
    {
        // 一个完整周期（2.6s）之后应当重新从透明开始，不能一直亮着。
        // 延迟 .9 秒起步，所以完整跑到 3.5 秒处才算第一圈结束。
        var atEnd = CapsuleAnimator.Frame(CapsuleKind.Idle, 3.48, 3.48, reduceMotion: false, level: 0);
        var restart = CapsuleAnimator.Frame(CapsuleKind.Idle, 3.52, 3.52, reduceMotion: false, level: 0);

        Assert.IsTrue(atEnd.RingOpacity < 0.12, "周期末必须淡到接近透明");
        Assert.IsTrue(restart.RingScale < atEnd.RingScale, "新周期必须从更小的尺寸重新开始");
    }

    [TestMethod]
    public void 待机不叠最外圈光环()
    {
        // 回归背景：原型 .halo（38px）与 ringRise（32px）同周期外扩，只差几像素，
        // 叠在一起是两圈模糊重叠，波纹反而看不出来。待机只保留一道波纹。
        for (var t = 0d; t < 6; t += 0.05)
        {
            var frame = CapsuleAnimator.Frame(CapsuleKind.Idle, t, t, reduceMotion: false, level: 0);
            Assert.AreEqual(0, frame.HaloOpacity, 0.001, $"待机第 {t:0.00} 秒不应有最外圈光环");
        }
    }


    [TestMethod]
    public void 预热转写整理回填仍在跑待机光环()
    {
        // 原型第 38 行 .halo 的基础规则就挂了 haloIdle，只有说话/告警/失败/成功另有覆盖。
        // 早期实现把这四个状态的光晕归零，看上去像卡死，这里逐状态锁住。
        foreach (var kind in new[]
                 {
                     CapsuleKind.Warming,
                     CapsuleKind.Transcribing,
                     CapsuleKind.Polishing,
                     CapsuleKind.Injecting,
                 })
        {
            var frame = CapsuleAnimator.Frame(kind, 0.3, 0.3, reduceMotion: false, level: 0);
            Assert.IsTrue(frame.HaloOpacity > 0.01, $"{kind} 状态下待机光环必须仍在运行");
        }
    }

    [TestMethod]
    public void 说话态光环持续外扩并淡出()
    {
        var early = CapsuleAnimator.Frame(CapsuleKind.Listening, 0.05, 0.05, reduceMotion: false, level: 0.5);
        var late = CapsuleAnimator.Frame(CapsuleKind.Listening, 1.1, 1.1, reduceMotion: false, level: 0.5);

        Assert.IsTrue(late.HaloScale > early.HaloScale, "说话光环必须向外扩");
        Assert.IsTrue(late.HaloOpacity < early.HaloOpacity, "外扩的同时必须淡出");
    }

    [TestMethod]
    public void 缺口弧持续旋转()
    {
        var at0 = CapsuleAnimator.Frame(CapsuleKind.Transcribing, 0, 0, reduceMotion: false, level: 0);
        var atHalf = CapsuleAnimator.Frame(CapsuleKind.Transcribing, 0.41, 0.41, reduceMotion: false, level: 0);

        Assert.AreEqual(0, at0.ArcRotation, 0.001);
        Assert.IsTrue(atHalf.ArcRotation > 100, "转写态半周期应转过约一百八十度");
    }

    [TestMethod]
    public void 整理比转写转得更快()
    {
        // 原型：thinking .82s / polish .55s / inject .4s，越往后越快。
        var thinking = Angle(CapsuleKind.Transcribing, 0.2);
        var polish = Angle(CapsuleKind.Polishing, 0.2);
        var inject = Angle(CapsuleKind.Injecting, 0.2);

        Assert.IsTrue(polish > thinking, "整理应比转写转得快");
        Assert.IsTrue(inject > polish, "回填应比整理转得快");
    }

    [TestMethod]
    public void 成功只闪一次()
    {
        var during = CapsuleAnimator.Frame(CapsuleKind.Done, 0.2, 0.2, reduceMotion: false, level: 0);
        var after = CapsuleAnimator.Frame(CapsuleKind.Done, 1.5, 1.5, reduceMotion: false, level: 0);

        Assert.IsTrue(during.HaloOpacity > 0, "成功时应有一次外扩闪光");
        Assert.AreEqual(0, after.HaloOpacity, 0.001);
        Assert.AreEqual(1, after.RingOpacity, 0.001);
    }

    [TestMethod]
    public void 失败抖动会收敛()
    {
        // 0.17s 为一段，取段内 1/4 处：此时偏移正好在峰值附近。
        var during = CapsuleAnimator.Frame(CapsuleKind.Failed, 0.042, 0.042, reduceMotion: false, level: 0);
        var after = CapsuleAnimator.Frame(CapsuleKind.Failed, 2, 2, reduceMotion: false, level: 0);

        Assert.AreNotEqual(0, Math.Abs(during.ShakeX), "抖动期间应有横向偏移");
        Assert.AreEqual(0, after.ShakeX, 0.001, "抖动结束后必须回到原位");
    }

    [TestMethod]
    public void 减少动画时仍然看得出在动()
    {
        // 减少动画不等于静止：弧仍要转，只是统一放慢到 2.4 秒一圈；否则用户分不清「省电」和「卡死」。
        var early = CapsuleAnimator.Frame(CapsuleKind.Polishing, 0, 0, reduceMotion: true, level: 0);
        var later = CapsuleAnimator.Frame(CapsuleKind.Polishing, 1.2, 1.2, reduceMotion: true, level: 0);

        Assert.AreNotEqual(early.ArcRotation, later.ArcRotation);
        Assert.AreEqual(180, later.ArcRotation, 0.5, "1.2 秒应正好转过半圈（2.4 秒一圈）");
    }

    [TestMethod]
    public void 减少动画时失败态不再抖动()
    {
        // 原型 reduced-motion 块：.capsule[data-kind="err"]{animation:none}。
        var frame = CapsuleAnimator.Frame(CapsuleKind.Failed, 0.042, 0.042, reduceMotion: true, level: 0);

        Assert.AreEqual(0, frame.ShakeX, 0.001);
    }

    [TestMethod]
    public void 胶囊锚点不做整体浮动()
    {
        // 原型里胶囊除各层自身动画外静止在锚点上，没有 translateY 漂移。
        var max = 0d;
        for (var t = 0d; t < 4; t += 0.01)
        {
            var frame = CapsuleAnimator.Frame(CapsuleKind.Idle, t, t, reduceMotion: false, level: 0);
            max = Math.Max(max, Math.Abs(frame.ShakeX));
        }

        Assert.AreEqual(0, max, 0.001, "待机态不应有任何整体位移");
        Assert.AreEqual(0, max, 0.001, "待机态不应有任何整体位移");
    }

    private static double Angle(CapsuleKind kind, double age) =>
        CapsuleAnimator.Frame(kind, age, age, reduceMotion: false, level: 0).ArcRotation;
}

/// <summary>面板入场与动作区联动。这几条是原型里最容易被做错的地方。</summary>
[TestClass]
public sealed class PanelMotionTests
{
    [TestMethod]
    public void 位移与缩放按二十四秒走完()
    {
        Assert.AreEqual(0, PanelMotion.Progress(0, showing: true, reduceMotion: false), 0.001);
        Assert.AreEqual(1, PanelMotion.Progress(0.24, showing: true, reduceMotion: false), 0.001);
        Assert.AreEqual(1, PanelMotion.Progress(1, showing: true, reduceMotion: false), 0.001);
    }

    [TestMethod]
    public void 透明度比位移先到位()
    {
        // 原型 opacity .16s / transform .24s，所以 0.16 秒时透明度满、缩放还没满。
        Assert.AreEqual(1, PanelMotion.Opacity(0.16, showing: true, reduceMotion: false), 0.001);
        Assert.IsTrue(
            PanelMotion.Progress(0.16, showing: true, reduceMotion: false) < 1,
            "位移/缩放此时不应已经结束");
    }

    [TestMethod]
    public void 收起时同样收拢回初始位移与缩放()
    {
        // 原型 .open 移除后 transition 反向跑，缩放要退回 .95、位移退回 10px。
        Assert.AreEqual(0, PanelMotion.Progress(0.24, showing: false, reduceMotion: false), 0.001);
        Assert.AreEqual(0, PanelMotion.Opacity(0.16, showing: false, reduceMotion: false), 0.001);
        Assert.AreEqual(
            PanelMotion.EnterScale,
            PanelMotion.Scale(PanelMotion.Progress(0.24, showing: false, reduceMotion: false), false),
            0.001);
        Assert.AreEqual(
            PanelMotion.EnterOffset,
            PanelMotion.Shift(PanelMotion.Progress(0.24, showing: false, reduceMotion: false), false),
            0.001);
    }

    [TestMethod]
    public void 入场从下往上位移()
    {
        var start = PanelMotion.Shift(0, reduceMotion: false);
        var end = PanelMotion.Shift(1, reduceMotion: false);

        Assert.AreEqual(PanelMotion.EnterOffset, start, 0.001);
        Assert.AreEqual(0, end, 0.001);
    }

    [TestMethod]
    public void 入场缩放收敛到1()
    {
        Assert.AreEqual(1, PanelMotion.Scale(1, reduceMotion: false), 0.001);
        Assert.AreEqual(PanelMotion.EnterScale, PanelMotion.Scale(0, reduceMotion: false), 0.001);
    }

    [TestMethod]
    public void 按钮按序号级联弹出()
    {
        // 同一时刻，前一个按钮的进度必须不小于后一个，这就是原型的 38ms 级联。
        const double moment = 0.12;
        var p0 = PanelMotion.ButtonPop(moment, 0, reduceMotion: false);
        var p1 = PanelMotion.ButtonPop(moment, 1, reduceMotion: false);
        var p2 = PanelMotion.ButtonPop(moment, 2, reduceMotion: false);

        Assert.IsTrue(p0 >= p1, "第一个按钮应领先");
        Assert.IsTrue(p1 >= p2, "第二个按钮应领先");
        Assert.IsTrue(p2 > 0, "第三个按钮此时也应该已经开始弹出");
        // 级联结束后全部就位。
        Assert.AreEqual(1, PanelMotion.ButtonPop(0.5, 3, reduceMotion: false), 0.001);
    }

    [TestMethod]
    public void 横隔条等按钮先露面()
    {
        // 动作区刚开始显示时不能有线：原型明确避免「先有一条线、还没有按钮」。
        Assert.AreEqual(0, PanelMotion.DividerOpacity(0, reduceMotion: false), 0.001);
        Assert.IsTrue(PanelMotion.ButtonPop(0.02, 0, reduceMotion: false) > 0, "按钮应比横隔条先出现");
    }

    [TestMethod]
    public void 横隔条从左画开且不冲过头()
    {
        // 原型这条用的是 cubic-bezier(.2,.9,.25,1)，没有 1.12 的过冲。
        Assert.AreEqual(0.5, PanelMotion.DividerScaleX(0, reduceMotion: false), 0.001);
        Assert.AreEqual(1, PanelMotion.DividerScaleX(1, reduceMotion: false), 0.001);

        var max = 0d;
        for (var t = 0d; t <= 1d; t += 0.005)
        {
            max = Math.Max(max, PanelMotion.DividerScaleX(t, reduceMotion: false));
        }

        Assert.IsTrue(max <= 1.0001, "横隔条不应超出满宽再退回");
    }

    [TestMethod]
    public void 减少动画时直接到位()
    {
        Assert.AreEqual(1, PanelMotion.ButtonPop(0.01, 3, reduceMotion: true), 0.001);
        Assert.AreEqual(1, PanelMotion.DividerOpacity(0.01, reduceMotion: true), 0.001);
        Assert.AreEqual(0, PanelMotion.Shift(0, reduceMotion: true), 0.001);
        Assert.AreEqual(1, PanelMotion.Scale(0, reduceMotion: true), 0.001);
    }
}
