namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 胶囊动效的待机分支。单独成 partial 文件：这一态的参数与原型差异最大（见策划 01），
/// 注释也最长，混在主文件里会把「通用关键帧翻译」和「待机专属设计」搅在一起，
/// 同时顶破 400 行上限。
/// <para>
/// 待机是用户看到时间最长的形态：程序常驻后台、没有语音活动时就一直停在这里。
/// 它必须读得出「还活着」——这是整个分支唯一的设计目标。
/// </para>
/// </summary>
public static partial class CapsuleAnimator
{
    /// <summary>
    /// 待机一帧：圆环外扩 + 错峰的第二道波纹 + 内圆呼吸。
    /// </summary>
    private static CapsuleFrame Idle(CapsuleFrame frame, double age, bool reduceMotion)
    {
        var period = reduceMotion ? ReducedIdlePeriod : RingRisePeriod;
        var ring = RingRise(age, period, reduceMotion);
        var halo = IdleHalo(age, period, reduceMotion);
        // coreBreath 不在 reduced-motion 的覆盖列表里，保持原周期。
        var breath = CoreBreath(age);
        return frame with
        {
            RingScale = ring.Scale,
            RingOpacity = ring.Opacity,
            // 待机启用外圈光环，但必须与圆环**错开相位**（而不是错开半径）。
            // 原型 .halo 与 ringRise 同周期同起点，两者只差 6px（缩放后更近），
            // 叠在一起就是两圈模糊重叠、波纹反而看不见。本轮改成错峰后，每 2.6 秒
            // 交替出一道波纹，且两道从不同时亮到 0.25 以上（见策划 01 §3.2 的数值验证）。
            HaloScale = halo.Scale,
            HaloOpacity = halo.Opacity,
            CoreScale = breath,
        };
    }

    /// <summary>
    /// 待机第二道波纹：与 <see cref="RingRise"/> 同周期、错开一个延迟。
    /// <para>
    /// 延迟取 1.4 秒而不是直觉上的半周期 1.3 秒：半周期错峰会让两道波的波谷撞在同一时刻，
    /// 反而制造出更长的暗场。1.4 秒给出全程最高的亮度下限，且两道从不同时超过 0.25。
    /// 起点 0.6875 让直径落在 22（刚出内圆），终点 1.25 让直径外扩到 40（比本体大一圈）。
    /// </para>
    /// </summary>
    private static (double Scale, double Opacity) IdleHalo(double age, double period, bool reduceMotion)
    {
        // 减少动画时同样错开，按周期比例取 55%，保持「两道交替」的节奏关系。
        var delay = reduceMotion ? period * 0.55 : 1.4;
        var peak = reduceMotion ? 0.30 : 0.45;
        if (age < delay)
        {
            return (0.6875, 0);
        }

        var t = Phase(age - delay, period);
        var scale = Lerp(0.6875, 1.25, Easing.Emphasis.At(t));
        var opacity = t < 0.20
            ? Lerp(0, peak, Easing.Emphasis.At(t / 0.20))
            : Lerp(peak, 0, Easing.Emphasis.At((t - 0.20) / 0.80));
        return (scale, opacity);
    }

    /// <summary>
    /// 待机圆环：<c>ringRise</c>，每 2.6 秒向外扩一道再淡出。
    /// <para>
    /// 与原型的两处差异（有意偏离，理由见策划 01 §5）：
    /// 一是起点从 <c>scale(.2)</c> 抬到 0.80——内圆（21）是不透明填充且后画，
    /// 直径 5.4 的圆点整圈藏在内圆底下，原型最亮的那一帧（直径 13.3、α .72）根本看不见；
    /// 抬到 0.80 后直径 21.6 从内圆边缘起步，全程不被遮挡，可见位移也从 5.3px 提到 13.4px。
    /// 二是去掉 0.9 秒延迟——延迟只制造开头的静止「闪一下再消失」和之后的空窗。
    /// </para>
    /// </summary>
    private static (double Scale, double Opacity) RingRise(double age, double period, bool reduceMotion)
    {
        var peak = reduceMotion ? 0.55 : 0.85;
        var t = Phase(age, period);
        var scale = Lerp(0.80, 1.30, Easing.Emphasis.At(t));
        var opacity = t < 0.15
            ? Lerp(0, peak, Easing.Emphasis.At(t / 0.15))
            : Lerp(peak, 0, Easing.Emphasis.At((t - 0.15) / 0.85));
        return (scale, opacity);
    }

    /// <summary>
    /// 内圆呼吸：<c>coreBreath</c>，50% 放大。
    /// <para>
    /// 原型是 1.06，这里提到 1.10：1.06 在 21px 内圆上只有 1.26px 直径变化，
    /// 而且原来图标不跟着缩放，内圆变大时图标相对变小，两个变化互相抵消。
    /// 图标同步缩放后（与原型 <c>.core svg</c> 一致）再把幅度提到 1.10，呼吸才读得出来。
    /// </para>
    /// </summary>
    private static double CoreBreath(double age)
    {
        var t = Phase(age, CoreBreathPeriod);
        return t < 0.5
            ? Lerp(1, 1.10, Easing.InOut.At(t / 0.5))
            : Lerp(1.10, 1, Easing.InOut.At((t - 0.5) / 0.5));
    }
}
