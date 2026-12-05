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
    public void 待机波纹从内圆边缘向外扩散()
    {
        // 有意偏离原型：原型 ringRise 是 scale(.2) → 1，但内圆（21）是不透明填充且后画，
        // 直径 5.4 的圆点整圈藏在内圆底下，最亮那帧（直径 13.3）根本看不见。
        // 所以起点抬到 0.80：直径 21.6 紧贴内圆边缘，全程不被遮挡。详见策划 01 §3.1。
        var early = CapsuleAnimator.Frame(CapsuleKind.Idle, 0.02, 0.02, reduceMotion: false, level: 0);
        var late = CapsuleAnimator.Frame(CapsuleKind.Idle, 2.4, 2.4, reduceMotion: false, level: 0);

        Assert.IsTrue(late.RingScale > early.RingScale, "圆环必须持续向外扩");
        Assert.IsTrue(late.RingScale > 1.25, "到周期末必须扩到 1.30 附近，可见位移才够");
    }

    [TestMethod]
    public void 待机波纹峰值不被内圆遮挡()
    {
        // 感知弱的根因：圆环最亮的时刻直径小于内圆，整圈被不透明内圆盖住。
        // 这里按绘制几何反算：峰值那一帧的直径必须大于内圆直径。
        var metrics = CapsuleMetrics.Default;
        var best = (Scale: 0d, Opacity: 0d);
        var haloBest = (Scale: 0d, Opacity: 0d);
        for (var t = 0d; t < 2.6; t += 0.005)
        {
            var frame = CapsuleAnimator.Frame(CapsuleKind.Idle, t, t, reduceMotion: false, level: 0);
            if (frame.RingOpacity > best.Opacity)
            {
                best = (frame.RingScale, frame.RingOpacity);
            }

            if (frame.HaloOpacity > haloBest.Opacity)
            {
                haloBest = (frame.HaloScale, frame.HaloOpacity);
            }
        }

        var ringDiameter = metrics.Ring * best.Scale;
        Assert.IsTrue(
            ringDiameter > metrics.Core,
            $"圆环峰值直径 {ringDiameter:0.##} 不大于内圆 {metrics.Core}，最亮的一帧会被整圈盖住");

        var haloDiameter = metrics.Halo * haloBest.Scale;
        Assert.IsTrue(
            haloDiameter > metrics.Core,
            $"光晕峰值直径 {haloDiameter:0.##} 不大于内圆 {metrics.Core}");
    }

    [TestMethod]
    public void 待机波纹一个周期后归零()
    {
        // 一个完整周期（2.6s）之后应当重新从透明开始，不能一直亮着。
        var atEnd = CapsuleAnimator.Frame(CapsuleKind.Idle, 2.58, 2.58, reduceMotion: false, level: 0);
        var restart = CapsuleAnimator.Frame(CapsuleKind.Idle, 2.62, 2.62, reduceMotion: false, level: 0);

        Assert.IsTrue(atEnd.RingOpacity < 0.12, "周期末必须淡到接近透明");
        Assert.IsTrue(restart.RingScale < atEnd.RingScale, "新周期必须从更小的尺寸重新开始");
    }

    [TestMethod]
    public void 待机两道波纹错峰而不叠成双圈()
    {
        // 原型 .halo 与 ringRise 同周期同起点，只差几像素，叠在一起是两圈模糊重叠。
        // 本轮改成错峰 1.4s（不是直觉上的半周期 1.3s：那会让两道波的波谷撞在一起）。
        // 验收两条：两道不同时亮到 0.25 以上；不存在超过一帧的暗场。
        // 暗场用一帧作阈值而不是要求“永远有光”：波纹必须从透明起步才能读成“从中心生出”，
        // 而两道交替已经把重启时的那一刻接住了——仅在程序刚启动的那一帧是全黑的。
        var metrics = CapsuleMetrics.Default;
        const double frameSeconds = 1.0 / 60;
        var darkSince = -1d;
        var longestDark = 0d;
        for (var t = 0d; t < 2.6 * 4; t += 0.005)
        {
            var frame = CapsuleAnimator.Frame(CapsuleKind.Idle, t, t, reduceMotion: false, level: 0);
            var brightest = Math.Max(frame.RingOpacity, frame.HaloOpacity);

            if (brightest < 0.08)
            {
                darkSince = darkSince < 0 ? t : darkSince;
                longestDark = Math.Max(longestDark, t - darkSince);
            }
            else
            {
                darkSince = -1;
            }

            if (frame.RingOpacity > 0.25 && frame.HaloOpacity > 0.25)
            {
                var gap = Math.Abs(metrics.Halo * frame.HaloScale - metrics.Ring * frame.RingScale);
                Assert.IsTrue(
                    gap >= 6,
                    $"待机第 {t:0.00} 秒两道波纹同时亮且只差 {gap:0.##}px，会糊成双圈");
            }
        }

        Assert.IsTrue(
            longestDark <= frameSeconds,
            $"待机存在 {longestDark:0.000}s 的暗场，超过一帧就看起来像停住了");
    }
    [TestMethod]
    public void 待机亮度起伏读得出节奏()
    {
        // 只保证「有变化」还不够：变化幅度太小和静止分不出来。
        // 一个周期内最亮那道波纹必须经历一次 ≥ 0.5 的明暗变化。
        var min = 1d;
        var max = 0d;
        for (var t = 0d; t < 2.6; t += 0.005)
        {
            var frame = CapsuleAnimator.Frame(CapsuleKind.Idle, t, t, reduceMotion: false, level: 0);
            var brightest = Math.Max(frame.RingOpacity, frame.HaloOpacity);
            min = Math.Min(min, brightest);
            max = Math.Max(max, brightest);
        }

        Assert.IsTrue(max - min >= 0.5, $"一个周期内亮度只变化了 {max - min:0.##}，看不太出来在动");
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
    public void 减少动画时待机仍然看得出在动()
    {
        // 待机不在原型 @media 的覆盖表里，但把波纹放慢到 4 秒是本项目追加的取值：
        // 待机是用户看到时间最长的形态，放成“几乎不动”就和卡死分不开。
        var min = 1d;
        var max = 0d;
        for (var t = 0d; t < 4; t += 0.005)
        {
            var frame = CapsuleAnimator.Frame(CapsuleKind.Idle, t, t, reduceMotion: true, level: 0);
            var brightest = Math.Max(frame.RingOpacity, frame.HaloOpacity);
            min = Math.Min(min, brightest);
            max = Math.Max(max, brightest);
        }

        Assert.IsTrue(max - min >= 0.25, $"减少动画时待机亮度只变化了 {max - min:0.##}，与卡死分不开");
    }

    [TestMethod]
    public void 减少动画时待机周期放慢到四秒()
    {
        // 同一个相位在两个时刻上取值相同，用这个反推周期：4s 处必须回到起点。
        var start = CapsuleAnimator.Frame(CapsuleKind.Idle, 0.1, 0.1, reduceMotion: true, level: 0);
        var wrapped = CapsuleAnimator.Frame(CapsuleKind.Idle, 4.1, 4.1, reduceMotion: true, level: 0);
        var halfway = CapsuleAnimator.Frame(CapsuleKind.Idle, 2.1, 2.1, reduceMotion: true, level: 0);

        Assert.AreEqual(start.RingScale, wrapped.RingScale, 1e-6, "4 秒应该正好一圈");
        Assert.AreNotEqual(start.RingScale, halfway.RingScale, "2 秒处不应回到起点，否则周期是 2 秒");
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
