namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 一帧的胶囊视觉参数。全部是相对尺寸倍率与透明度，不含绝对像素，
/// 所以同一套动效在任意「胶囊尺寸」下比例一致。
/// <para>
/// 这里没有整体位移字段：原型里胶囊除各层自身动画外静止在锚点上，不做上下浮动。
/// </para>
/// </summary>
public readonly record struct CapsuleFrame(
    double RingScale,
    double RingOpacity,
    double RingGlow,
    double HaloScale,
    double HaloOpacity,
    double ArcRotation,
    double ArcOpacity,
    double CoreScale,
    double IconOffsetY,
    double IconOpacity,
    double ShakeX)
{
    public static CapsuleFrame Still { get; } = new(
        RingScale: 1,
        RingOpacity: 0.3,
        RingGlow: 0,
        HaloScale: 1,
        HaloOpacity: 0,
        ArcRotation: 0,
        ArcOpacity: 0,
        CoreScale: 1,
        IconOffsetY: 0,
        IconOpacity: 1,
        ShakeX: 0);
}

/// <summary>
/// 胶囊动效的数值计算：把原型 CSS 里的 <c>@keyframes</c> 与 <c>animation</c> 声明
/// 逐条翻译成对 <paramref name="age"/>（进入当前形态后经过的秒数）的函数。
/// <para>
/// 为什么不用 Arc 属性动画：胶囊是自绘控件，圆环、光晕、缺口弧、内圆、图标五层要在同一帧里
/// 互相同步（弧转一圈的同时光环正好散完），用多条独立动画轨道对齐节奏比直接算更难维护。
/// 这里一个函数给出整帧，寄存器里算完就画，没有动画对象、没有时钟漂移。
/// </para>
/// <para>
/// 纯函数、无状态、无分配：每次调用只做浮点运算，单元测试可以直接断言任意时刻的值。
/// </para>
/// </summary>
public static partial class CapsuleAnimator
{
    // ---- 待机专属时长。待机分支抽到 CapsuleAnimator.Idle.cs，
    // 因为它的参数与原型差异最大、注释最长，留在主文件会把行数顶过 400。 ----
    private const double HaloIdlePeriod = 2.6;
    private const double RingRisePeriod = 2.6;
    private const double CoreBreathPeriod = 2.6;
    private const double RingPulseFast = 0.62;
    private const double RingPulseSlow = 1.1;
    private const double RingPulsePolish = 0.9;
    private const double HaloVoiceFast = 1.15;
    private const double HaloVoiceSlow = 2.0;
    private const double HaloVoiceFail = 1.6;
    private const double OkBurst = 0.75;
    private const double DropInPeriod = 0.6;
    private const double ShakePeriod = 0.17;
    private const int ShakeCount = 6;

    // spin 周期：预热 1.4 / 转写 .82 / 整理 .55 / 回填 .4
    private const double SpinWarming = 1.4;
    private const double SpinThinking = 0.82;
    private const double SpinPolish = 0.55;
    private const double SpinInject = 0.4;

    // ---- prefers-reduced-motion 的逐项覆盖（原型 @media 块） ----
    // .halo{animation-duration:6s!important} / 说话与整理的 .ring{1.8s!important} /
    // .arc{2.4s!important} / err 抖动 animation:none。
    // 原型不是「统一乘一个系数」：内圆呼吸没被覆盖，告警圆环脉动也没被覆盖，
    // 所以这里也是逐项给值，不能共用一份时长。
    // 待机不在原型 @media 的覆盖表里，但把待机波纹放慢到 4 秒是本项目追加的取值：
    // 原型若直接套用「减少动画 = 几乎不动」，待机就会和卡死分不开，见策划 01 §3.5。
    private const double ReducedHaloPeriod = 6;
    private const double ReducedRingPulse = 1.8;
    private const double ReducedSpin = 2.4;
    private const double ReducedIdlePeriod = 4;

    public static CapsuleFrame Frame(
        CapsuleKind kind,
        double age,
        double seconds,
        bool reduceMotion,
        double level)
    {
        if (age < 0)
        {
            age = 0;
        }

        var tone = CapsuleKindMap.ToneOf(kind);
        var frame = CapsuleFrame.Still;
        var shake = 0d;

        // 原型 .halo 的基础规则就是 animation:haloIdle 2.6s infinite，
        // 说话 / 告警 / 失败 / 成功另有各自的 halo 动画覆盖它；
        // 其余状态（预热、转写、整理、回填）都还在跑 haloIdle。
        // 旧实现把这些状态的光晕归零，看上去就是「干活的时侯整个死了」。
        var idleHalo = HaloIdle(age, reduceMotion ? ReducedHaloPeriod : HaloIdlePeriod);
        frame = frame with
        {
            HaloScale = idleHalo.Scale,
            HaloOpacity = idleHalo.Opacity,
        };

        switch (kind)
        {
            case CapsuleKind.Idle:
                frame = Idle(frame, age, reduceMotion);
                break;

            case CapsuleKind.Warming:
                frame = frame with
                {
                    RingOpacity = 0.16,
                    ArcOpacity = 0.95,
                    ArcRotation = Spin(age, SpinOf(SpinWarming, reduceMotion)),
                };
                break;

            case CapsuleKind.Listening:
                // 说话态：圆环做 .62s 的脉动 + box-shadow 柔光，光晕外扩。
                var liveHalo = HaloVoice(age, reduceMotion ? ReducedHaloPeriod : HaloVoiceFast);
                frame = frame with
                {
                    RingScale = RingPulse(age, reduceMotion ? ReducedRingPulse : RingPulseFast),
                    RingOpacity = 0.8,
                    RingGlow = 0.34,
                    HaloScale = liveHalo.Scale,
                    HaloOpacity = liveHalo.Opacity,
                };
                break;

            case CapsuleKind.Ready:
                // 待发送：整理已完成、等用户按发送。既不在采集也不在处理中，
                // 所以圆环静态常亮、不脉动、不转弧——别让「已就绪」读成「还在干活」。
                frame = frame with
                {
                    RingScale = 1,
                    RingOpacity = 0.62,
                    RingGlow = 0.30,
                    ArcOpacity = 0,
                };
                break;

            case CapsuleKind.Transcribing:
                frame = frame with
                {
                    RingOpacity = 0.24,
                    ArcOpacity = 1,
                    ArcRotation = Spin(age, SpinOf(SpinThinking, reduceMotion)),
                };
                break;

            case CapsuleKind.Polishing:
                var polishHalo = idleHalo;
                frame = frame with
                {
                    RingScale = RingPulse(age, reduceMotion ? ReducedRingPulse : RingPulsePolish),
                    RingOpacity = 0.5,
                    RingGlow = 0.3,
                    ArcOpacity = 1,
                    ArcRotation = Spin(age, SpinOf(SpinPolish, reduceMotion)),
                    HaloScale = polishHalo.Scale,
                    HaloOpacity = polishHalo.Opacity,
                };
                break;

            case CapsuleKind.Injecting:
                var drop = reduceMotion ? (OffsetY: 0d, Opacity: 1d) : DropIn(age);
                frame = frame with
                {
                    RingScale = 0.86,
                    RingOpacity = 0.35,
                    ArcOpacity = 1,
                    ArcRotation = Spin(age, SpinOf(SpinInject, reduceMotion)),
                    IconOffsetY = drop.OffsetY,
                    IconOpacity = drop.Opacity,
                };
                break;

            case CapsuleKind.Done:
                // 成功：整圈亮起 + 一次性外扩闪光。爆完之后光环不再出现（CSS 默认 fill-mode: none）。
                var burstSeconds = reduceMotion ? ReducedHaloPeriod : OkBurst;
                var burst = age < burstSeconds ? OkBurstAt(age, burstSeconds) : (Scale: 1d, Opacity: 0d);
                frame = frame with
                {
                    RingOpacity = 1,
                    RingGlow = 0.46,
                    HaloScale = burst.Scale,
                    HaloOpacity = burst.Opacity,
                };
                break;

            case CapsuleKind.Warn:
                var warnHalo = HaloVoice(age, reduceMotion ? ReducedHaloPeriod : HaloVoiceSlow);
                frame = frame with
                {
                    RingScale = RingPulse(age, RingPulseSlow),
                    RingOpacity = 0.7,
                    HaloScale = warnHalo.Scale,
                    HaloOpacity = warnHalo.Opacity,
                };
                break;

            case CapsuleKind.Failed:
                var failHalo = HaloVoice(age, reduceMotion ? ReducedHaloPeriod : HaloVoiceFail);
                frame = frame with
                {
                    RingOpacity = 0.85,
                    HaloScale = failHalo.Scale,
                    HaloOpacity = failHalo.Opacity,
                };
                // 原型的 reduced-motion 块里 .capsule[data-kind="err"]{animation:none}，
                // 抖动整个去掉，但失败色与提示保留，信息不丢。
                shake = reduceMotion ? 0 : Shake(age);
                break;
        }

        // 原型里胶囊除自身各层动画外静止在锚点上，没有整体位移。
        // 旧实现加了一个 ±1.5px 的正弦漂移，让整个胶囊看起来在「飘」，已在原型中确认不存在。
        return frame with
        {
            ShakeX = shake,
            RingGlow = tone == CapsuleTone.Accent ? frame.RingGlow : frame.RingGlow * 0.6,
        };
    }

    /// <summary>
    /// 待机光环：<c>haloIdle</c>。0% 缩到 .12、透明，16% 到 .62 亮度，100% 扩到 1 并消失。
    /// <para>
    /// 预热 / 转写 / 整理 / 回填共用这一条：那些状态下圆环是静态的或只做微幅脉动，
    /// 光环是唯一的外扩信号，所以照原型原样跑，不参与待机的错峰改造。
    /// </para>
    /// </summary>
    private static (double Scale, double Opacity) HaloIdle(double age, double period)
    {
        var t = Phase(age, period);
        var scale = Lerp(0.12, 1, Easing.Emphasis.At(t));
        var opacity = t < 0.16
            ? Lerp(0, 0.62, Easing.Emphasis.At(t / 0.16))
            : Lerp(0.62, 0, Easing.Emphasis.At((t - 0.16) / 0.84));
        return (scale, opacity);
    }

    /// <summary>
    /// 圆环脉动：<c>ringPulse</c>，<c>alternate</c> 方向，所以按三角波取值：
    /// 前半程 .93 → 1.07，后半程原路退回，循环无缝。
    /// </summary>
    private static double RingPulse(double age, double period)
    {
        var t = Phase(age, period * 2);
        var triangle = t <= 0.5 ? t * 2 : 2 - t * 2;
        return Lerp(0.93, 1.07, Easing.InOut.At(triangle));
    }

    /// <summary>说话 / 告警光环：<c>haloVoice</c>，.55 → 1.06 并淡出。</summary>
    private static (double Scale, double Opacity) HaloVoice(double age, double period)
    {
        var t = Phase(age, period);
        var eased = Easing.Out.At(t);
        return (Lerp(0.55, 1.06, eased), Lerp(0.5, 0, eased));
    }

    /// <summary>成功闪光：<c>okBurst</c>，一次性的 .4 → 1.5 外扩。</summary>
    private static (double Scale, double Opacity) OkBurstAt(double age, double duration)
    {
        var eased = Easing.Out.At(age / duration);
        return (Lerp(0.4, 1.5, eased), Lerp(0.9, 0, eased));
    }

    /// <summary>回填图标下落：<c>dropIn</c>，-2px → +2px → -2px，透明度同步起伏。</summary>
    private static (double OffsetY, double Opacity) DropIn(double age)
    {
        var t = Phase(age, DropInPeriod);
        if (t < 0.55)
        {
            var p = Easing.Out.At(t / 0.55);
            return (Lerp(-2, 2, p), Lerp(0.5, 1, p));
        }

        var back = Easing.Out.At((t - 0.55) / 0.45);
        return (Lerp(2, -2, back), Lerp(1, 0.5, back));
    }

    /// <summary>失败抖动：<c>shake</c>，.17 秒一段共 6 段，左右各 2px。</summary>
    private static double Shake(double age)
    {
        const double total = ShakePeriod * ShakeCount;
        if (age >= total)
        {
            return 0;
        }

        var t = Phase(age, ShakePeriod);
        if (t < 0.25)
        {
            return Lerp(0, -2, Easing.InOut.At(t / 0.25));
        }

        if (t < 0.75)
        {
            return Lerp(-2, 2, Easing.InOut.At((t - 0.25) / 0.5));
        }

        return Lerp(2, 0, Easing.InOut.At((t - 0.75) / 0.25));
    }

    /// <summary>减少动画时缺口弧统一放慢到 2.4 秒一圈（原型 <c>.arc{animation-duration:2.4s}</c>）。</summary>
    private static double SpinOf(double period, bool reduceMotion) =>
        reduceMotion ? ReducedSpin : period;

    /// <summary>线性旋转角度（度）。CSS <c>spin</c> 是 linear，所以不做缓动。</summary>
    private static double Spin(double age, double period) =>
        period <= 0 ? 0 : Phase(age, period) * 360;

    /// <summary>
    /// 周期内进度，返回 0–1。
    /// <para>
    /// 返回的是「比例」而不是「秒数余量」：下面各关键帧函数都把它当 0–1 的 t 用，
    /// 旋转还要再乘 360 得到角度。早期写成 <c>age % period</c> 时，
    /// 0–1 秒之外的比例全部大于 1，被各处的 <c>Math.Clamp</c> 夹成满值，
    /// 表现为「动画一开始就跳到终点、之后不再变化」。
    /// </para>
    /// </summary>
    private static double Phase(double age, double period)
    {
        if (period <= 0)
        {
            return 0;
        }

        var value = age % period;
        if (value < 0)
        {
            value += period;
        }

        return value / period;
    }

    private static double Lerp(double from, double to, double progress) =>
        from + (to - from) * progress;
}
