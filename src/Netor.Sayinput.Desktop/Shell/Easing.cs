namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// CSS <c>cubic-bezier()</c> 的等价实现。
/// <para>
/// 原型（<c>docs/界面原型/胶囊与面板动效.html</c>）的全部节奏都写在 CSS transition / animation 里，
/// 改成本机自绘后若换成线性或指数逼近，手感会明显走样：原型的环扩散、面板弹出、按钮 pop
/// 都靠特定曲线出「先快后缓」的收尾。这里按同样的四个控制点重算，曲线与原文件一一对应。
/// </para>
/// <para>
/// 纯浮点计算，不碰反射与动态代码生成，Native AOT 下没有额外裁剪风险，也不需要额外登记。
/// 结构体 + 静态只读字段：每帧调用不产生堆分配。
/// </para>
/// </summary>
public readonly struct Easing
{
    private readonly double _x1;
    private readonly double _y1;
    private readonly double _x2;
    private readonly double _y2;

    public Easing(double x1, double y1, double x2, double y2)
    {
        _x1 = x1;
        _y1 = y1;
        _x2 = x2;
        _y2 = y2;
    }

    /// <summary>cubic-bezier(.32,.72,.3,1)：胶囊环扩散、idle 呼吸的主曲线。</summary>
    public static readonly Easing Emphasis = new(0.32, 0.72, 0.30, 1.00);

    /// <summary>ease-in-out，等价 cubic-bezier(.42,0,.58,1)。</summary>
    public static readonly Easing InOut = new(0.42, 0, 0.58, 1);

    /// <summary>ease-out，等价 cubic-bezier(0,0,.58,1)。</summary>
    public static readonly Easing Out = new(0, 0, 0.58, 1);

    /// <summary>cubic-bezier(.2,.9,.25,1.12)：面板弹出与横隔条画开的轻微回弹。</summary>
    public static readonly Easing Overshoot = new(0.20, 0.90, 0.25, 1.12);

    /// <summary>cubic-bezier(.2,.9,.25,1)：面板内容位移，不带回弹。</summary>
    public static readonly Easing Settle = new(0.20, 0.90, 0.25, 1.00);

    public static Easing Linear => default;

    /// <summary>按进度取缓动后的值。<paramref name="progress"/> 会被夹到 0–1。</summary>
    public double At(double progress)
    {
        if (progress <= 0)
        {
            return 0;
        }

        if (progress >= 1)
        {
            return 1;
        }

        // 三次贝塞尔 x(t) 在 [0,1] 上单调，用二分找到使 x(t) = progress 的 t，再取 y(t)。
        // 18 次迭代把区间收到 4e-6，远小于 1/60 秒一帧能感知的差异。
        var lo = 0d;
        var hi = 1d;
        for (var i = 0; i < 18; i++)
        {
            var mid = (lo + hi) / 2;
            if (Control(mid, _x1, _x2) < progress)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return Control((lo + hi) / 2, _y1, _y2);
    }

    private static double Control(double t, double p1, double p2)
    {
        var invert = 1 - t;
        return 3 * invert * invert * t * p1 + 3 * invert * t * t * p2 + t * t * t;
    }
}
