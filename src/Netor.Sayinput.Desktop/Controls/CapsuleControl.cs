using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;


namespace Netor.Sayinput.Desktop.Controls;

/// <summary>
/// 悬浮胶囊。五层结构照 <c>docs/界面原型/胶囊与面板动效.html</c> 实现：
/// 光晕、圆环、缺口弧、内圆、图标，全部画在同一个中心点上。
/// <para>
/// 窗口是一个正方形安全边界，圆环恒在窗口正中。以前靠窗口宽高分别变化来做形态，
/// 圆环就会被推向右半边、或者被窗口边缘裁掉一条；现在形态变化只改绘制参数，窗口只跟随尺寸设置。
/// </para>
/// <para>
/// 每帧的形态参数由 <see cref="CapsuleAnimator"/> 纯函数给出，控件本身只持有一个「进入当前形态的时刻」，
/// 不持有任何动画对象，因此没有时钟漂移，也不会在形态切换时残留上一段的进度。
/// </para>
/// <para>
/// 配色只用 <see cref="OverlayPalette.Floating"/> 这一套深色取值，不跟系统深浅主题走：
/// 原型只有一套配色，胶囊要盖在任何桌面之上，浅色内圆配浅色玻璃会直接糊成一片。
/// </para>
/// </summary>
public sealed partial class CapsuleControl
{
    private CapsuleMetrics _metrics = CapsuleMetrics.Default;
    private CapsuleKind _kind = CapsuleKind.Idle;
    private double _kindSince;
    private double _now;
    private bool _reduceMotion;
    private bool _copied;
    private bool _warning;
    private int _shakeToken;
    private int _doneToken;
    private double _shakeUntil = -1;
    private double _doneUntil = -1;

    /// <summary>窗口应取的正方形边长（逻辑像素）。比胶囊本体大一圈，给外扩的光晕留位置。</summary>
    public int BoxSide => _metrics.WindowSide;

    /// <summary>当帧的胶囊尺寸，供窗口计算面板底边距。</summary>
    public CapsuleMetrics Metrics => _metrics;

    /// <summary>当前形态。供测试确认状态切换确实发生（不是靠看截图）。</summary>
    public CapsuleKind Kind => _kind;

    /// <summary>
    /// 当前形态已经跑了多少秒。
    /// <para>
    /// 它直接反映时钟有没有接上：一直返回 0 就说明 <c>Apply</c> 收到的时间没有前进，
    /// 这正是动效全停、切换看不见变化、<c>Done</c> 不退场的共同原因。
    /// </para>
    /// </summary>
    public double KindAge => _now - _kindSince;

    /// <summary>
    /// 当帧要交给绘制的参数。
    /// <para>
    /// 单独抽成公开属性：测试要能确认「同一形态随时间产生不同画面」，
    /// 否则「动效是否真的在跑」只能靠肉眼看截图。
    /// <see cref="Render"/> 用的是同一份计算，不存在两套逻辑。
    /// </para>
    /// </summary>
    public CapsuleFrame Frame =>
        CapsuleAnimator.Frame(_kind, _now - _kindSince, _now, _reduceMotion, level: 0);

    /// <summary>
    /// 把 ViewModel 的状态搬到控件上，同时推进动画时钟。
    /// <para>
    /// <paramref name="seconds"/> 是调用方的单调时间轴（秒）。它<b>必须</b>从这里进来，
    /// 而不是另开一个 <c>Advance</c> 方法：早期把「推进时间」和「更新形态」拆成两次调用后，
    /// 只改形态没接时间的那一轮，<c>_now</c> 永远是 0，
    /// 于是 <c>age = _now - _kindSince</c> 恒为 0——所有动效停在第一帧，形态切换也看不见变化。
    /// 合并成一个入口后，只要调了 <c>Apply</c>，时间就一定在走。
    /// </para>
    /// <para>
    /// 参数是几个裸值而不是 <c>ShellViewModel</c>：控件只关心「画哪个形态」与两个一次性令牌，
    /// 不关心命令、页面、设置保存。解耦之后离屏预览与单测可以直接驱动真实渲染，
    /// 不用为了截一张图去构造整个 ViewModel。
    /// </para>
    /// <para>
    /// <paramref name="hasFinal"/> 表示「本轮整理已产出终稿、文字仍在缓冲里」，
    /// 它把待发送（<see cref="CapsuleKind.Ready"/>）从常驻聆听里分出来。
    /// </para>
    /// <para>
    /// <paramref name="assistantActive"/> 表示助手通话进行中：此时主状态机停在 <c>Sleeping</c>，
    /// 不传进来胶囊就一直停在待机。与 <paramref name="awake"/> 同层，都归到聆听形态。
    /// </para>
    /// </summary>
    public void Apply(
        double seconds,
        AppState status,
        bool speaking,
        bool copied,
        bool warning,
        double overlaySizePx,
        int nodToken,
        int shakeToken,
        bool reduceMotion,
        bool awake = false,
        bool hasFinal = false,
        bool assistantActive = false)
    {
        _now = seconds;
        _reduceMotion = reduceMotion;
        _copied = copied;
        _warning = warning;
        _metrics = CapsuleMetrics.For(overlaySizePx);

        var kind = CapsuleKindMap.Resolve(status, speaking, _copied, _warning, _now < _doneUntil, awake, hasFinal, assistantActive);

        // 成功闪一下：回填完成回到聆听、或缓冲被清空时 NodToken +1。
        // 用它当「刚发生了一件成功的事」的信号，不给状态机新增一个只活 0.9 秒的状态。
        if (nodToken != _doneToken)
        {
            _doneToken = nodToken;
            _doneUntil = _now + CapsuleKindMap.DoneSeconds;
        }

        // 成功闪光只覆盖「静止」形态（待机 / 待发送）：
        // 一是发送成功后 awake / hasFinal 可能还是真（唤醒常驻时 awake 一直为真），
        //    若交给 Resolve 会得到 Listening 或 Ready，绿色对勾根本不会出现——
        //    表现就是「发送完成，胶囊状态没恢复」。
        // 二是不能盖掉正在干活或出错的状态：0.9 秒内按下 PTT 要立刻看到聆听，
        //    失败与告警也不能被伪装成成功。
        if (_now < _doneUntil && kind is CapsuleKind.Idle or CapsuleKind.Ready)
        {
            kind = CapsuleKind.Done;
        }

        // 抖动：焦点没找到时触发。原型把 shake 挂在失败态上，这里额外允许它在任意形态抖一次，
        // 因为「回填失败」在视觉上已经落到告警色，抖动只是加强，不该被形态判定吃掉。
        if (shakeToken != _shakeToken)
        {
            _shakeToken = shakeToken;
            _shakeUntil = _now + 0.4;
        }

        // 形态到所有叠加规则（成功闪光、失败保留）都定完之后才提交，
        // 否则先提交、后覆盖，覆盖永远不生效。切换形态时重置起始时刻，
        // 让新形态的动效从 0 开始跑，而不是接着上一段的进度。
        if (kind != _kind)
        {
            _kind = kind;
            _kindSince = _now;
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var palette = OverlayPalette.Floating(Accessibility.HighContrast);
        var frame = Frame;

        var center = new Point(
            Bounds.Width / 2 + frame.ShakeX + ShakeOffset(),
            Bounds.Height / 2);

        var accent = ToneColor(_kind, palette);
        DrawHalo(context, accent, center, frame);
        DrawRing(context, palette, accent, center, frame);
        DrawArc(context, accent, center, frame);
        DrawCore(context, palette, center, frame);
        DrawGlyph(context, accent, center, frame);
    }

    private double ShakeOffset()
    {
        // 抖动与形态动画共用同一套时间轴：失败态自带的 shake 已由 CapsuleAnimator 给出，
        // 这里只处理「由焦点缺失触发的一次性抖动」，两者不叠加时取最强者。
        if (_now >= _shakeUntil)
        {
            return 0;
        }

        var remaining = _shakeUntil - _now;
        return Math.Sin((0.4 - remaining) * Math.PI * 18) * 2.4;
    }

    private static Color ToneColor(CapsuleKind kind, OverlayPalette palette) => kind switch
    {
        CapsuleKind.Warn => palette.Warn,
        CapsuleKind.Failed => palette.Err,
        _ => palette.Accent,
    };
}
