using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 面板玻璃的显隐与入场动效，逐条对应原型
/// <c>.panel</c> 的
/// <c>transition:opacity .16s ease-out, transform .24s cubic-bezier(.2,.9,.25,1.12)</c>。
/// <para>
/// 关键点：opacity 与 transform 是两条独立时长的过渡，不是同一条曲线跑到底。
/// 透明度 0.16 秒先到位，位移与缩放 0.24 秒后到位，所以面板看起来是「先显形、再落位」。
/// 旧实现把两者绑在同一个进度上，还让收缩时缩放恒为 1（只淡出、不收回），
/// 退出时看起来像整块被硬拔掉，而不是收拢回胶囊。
/// </para>
/// <para>
/// 抽成纯函数是为了能被单元测试与调用方共用：面板窗口只需要每帧问一次「现在该是多少」，
/// 不用在窗口里散落一堆计时器字段，也不会出现「窗口已隐藏但进度还在跑」的状态。
/// </para>
/// </summary>
public static class PanelMotion
{
    /// <summary>透明度过渡时长（秒）。原型 <c>opacity .16s ease-out</c>，进出同值。</summary>
    public const double FadeSeconds = 0.16;

    /// <summary>位移与缩放过渡时长（秒）。原型 <c>transform .24s</c>，进出同值。</summary>
    public const double TransformSeconds = 0.24;

    /// <summary>入场起始位移（逻辑像素）。原型 <c>translateY(10px) scale(.95)</c>。</summary>
    public const double EnterOffset = 10;

    /// <summary>入场起始缩放。</summary>
    public const double EnterScale = 0.95;

    /// <summary>按钮弹出时长（秒）。原型 <c>pop .18s</c>。</summary>
    public const double PopSeconds = 0.18;

    /// <summary>相邻按钮的弹出延迟（秒）。原型 <c>animationDelay = i * 38ms</c>。</summary>
    public const double PopStagger = 0.038;

    /// <summary>横隔条淡入时长（秒）。原型 <c>opacity .2s ease-out</c>。</summary>
    public const double DividerFadeSeconds = 0.20;

    /// <summary>横隔条画开时长（秒）。原型 <c>transform .34s cubic-bezier(.2,.9,.25,1)</c>。</summary>
    public const double DividerDrawSeconds = 0.34;

    /// <summary>
    /// 横隔条的起始等待：按钮已经开始弹出后再画线，避免出现「先有一条线、还没有按钮」的空档。
    /// 原型用两帧 rAF 实现，等效约 0.03 秒。
    /// </summary>
    public const double DividerDelay = 0.03;

    /// <summary>
    /// 位移/缩放的进度：1 表示完全展开就位，0 表示完全收起。
    /// 进出都走同一段 0.24 秒的 transform 过渡，只是方向相反。
    /// </summary>
    public static double Progress(double age, bool showing, bool reduceMotion)
    {
        if (reduceMotion)
        {
            // 减少动画：直接到位，不做位移与缩放，只保留一次极短的透明度过渡以免闪烁。
            return showing ? (age >= 0.05 ? 1 : 0) : 0;
        }

        return showing
            ? Math.Clamp(age / TransformSeconds, 0, 1)
            : Math.Clamp(1 - age / TransformSeconds, 0, 1);
    }

    /// <summary>透明度：走独立的 0.16 秒过渡，比位移先到位。</summary>
    public static double Opacity(double age, bool showing, bool reduceMotion)
    {
        if (reduceMotion)
        {
            return showing ? 1 : 0;
        }

        return showing
            ? Math.Clamp(age / FadeSeconds, 0, 1)
            : Math.Clamp(1 - age / FadeSeconds, 0, 1);
    }

    /// <summary>缩放：<c>.95 → 1</c>，走带回弹的曲线。收起时原路退回 <c>.95</c>。</summary>
    public static double Scale(double progress, bool reduceMotion)
    {
        if (reduceMotion)
        {
            return 1;
        }

        var eased = Easing.Overshoot.At(Math.Clamp(progress, 0, 1));
        return EnterScale + (1 - EnterScale) * eased;
    }

    /// <summary>纵向位移：<c>10px → 0</c>。收起时重新落回 <c>10px</c>。</summary>
    public static double Shift(double progress, bool reduceMotion)
    {
        if (reduceMotion)
        {
            return 0;
        }

        return EnterOffset * (1 - Easing.Overshoot.At(Math.Clamp(progress, 0, 1)));
    }

    /// <summary>
    /// 第 <paramref name="index"/> 个按钮的弹出进度。
    /// <paramref name="actsAge"/> 是动作区开始显示之后的秒数；负值或按钮还没轮到就返回 0。
    /// </summary>
    public static double ButtonPop(double actsAge, int index, bool reduceMotion)
    {
        if (reduceMotion)
        {
            return actsAge > 0 ? 1 : 0;
        }

        var start = index * PopStagger;
        var t = (actsAge - start) / PopSeconds;
        return Math.Clamp(t, 0, 1);
    }

    /// <summary>横隔条透明度：等按钮先露面再淡入，走 <c>ease-out</c>。</summary>
    public static double DividerOpacity(double actsAge, bool reduceMotion)
    {
        if (reduceMotion)
        {
            return actsAge > 0 ? 1 : 0;
        }

        var t = Math.Clamp((actsAge - DividerDelay) / DividerFadeSeconds, 0, 1);
        return Easing.Out.At(t);
    }

    /// <summary>
    /// 横隔条横向画开：<c>scaleX .5 → 1</c>，原点在左。
    /// 原型这条用的是 <c>cubic-bezier(.2,.9,.25,1)</c>（没有 1.12 的过冲），
    /// 只有面板本体的 transform 才带过冲。用错曲线会看到横线冲过头再退回来。
    /// </summary>
    public static double DividerScaleX(double actsAge, bool reduceMotion)
    {
        if (reduceMotion)
        {
            return 1;
        }

        var t = Math.Clamp((actsAge - DividerDelay) / DividerDrawSeconds, 0, 1);
        return 0.5 + 0.5 * Easing.Settle.At(t);
    }

    /// <summary>
    /// 窗体内的玻璃是否还需要绘制：只要还有一丁点透明度就不能隐藏，
    /// 否则收起动画会在中途被硬切掉。
    /// </summary>
    public static bool NeedsPaint(double age, bool showing, bool reduceMotion) =>
        Opacity(age, showing, reduceMotion) > 0.001;
}

/// <summary>面板内容的色调，对应原型 <c>data-tone</c>。</summary>
public enum PanelTone
{
    None = 0,
    Live = 1,
    Busy = 2,
    Warn = 3,
    Failed = 4,
}

/// <summary>面板色调的判定：只由既有状态与快照条件决定，不新增状态。</summary>
public static class PanelToneMap
{
    /// <param name="awake">
    /// 语音唤醒模式下已唤醒、还没开口。它和 <paramref name="speaking"/> 一样属于「在听」：
    /// 这个模式下不存在 PTT 的按下动作，<c>IsSpeaking</c> 永远是 false，
    /// 只看它的话面板永远拿不到 live 色调，录音中的边框呼吸与扫光就全丢了。
    /// </param>
    public static PanelTone Resolve(
        AppState status,
        bool speaking,
        bool copied,
        bool hasWarning,
        bool hasFailure,
        bool awake = false)
    {
        if (hasFailure)
        {
            return PanelTone.Failed;
        }

        if (status is AppState.Faulted or AppState.Degraded)
        {
            return PanelTone.Failed;
        }

        if (copied || hasWarning)
        {
            return PanelTone.Warn;
        }

        // 说话时是「live」：边框呼吸 + 一道光扫过。转写 / 整理 / 回填是「busy」。
        if (speaking || awake)
        {
            return PanelTone.Live;
        }

        return status is AppState.Transcribing or AppState.Polishing or AppState.Injecting
            ? PanelTone.Busy
            : PanelTone.None;
    }
}
