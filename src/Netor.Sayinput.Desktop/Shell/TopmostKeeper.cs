namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 「再压回顶层」的节流器：到点返回一次，调用方据此重新断言窗口置顶。
/// <para>
/// <b>为什么需要重申：</b>置顶只解决同层级之间的先后。后启动的置顶窗、被用户手动
/// 「保持在其他窗口前面」的程序、以及全屏应用退出时的层级恢复，都可能在系统里把悬浮窗挤到下面。
/// 平台层没有「我被盖住了」这种可靠事件，只能定期再断言一次。
/// </para>
/// <para>
/// <b>为什么是半秒：</b>间隔太短是每帧一次系统调用，收益为零；间隔太长，被盖住的那段时间肉眼可见。
/// 面板与胶囊各自持有一个实例：两者独立显隐，不能共用同一份计时。
/// </para>
/// <para>
/// 纯逻辑、不碰平台 API：节流判定可单测，真机效果只取决于平台层有没有真的把窗口放回顶层，
/// 两件事分开验证。
/// </para>
/// </summary>
public sealed class TopmostKeeper
{
    /// <summary>默认重申间隔。随自绘帧推进，实际生效精度受帧率限制（16 ms 或 33 ms）。</summary>
    public const double DefaultIntervalSeconds = 0.5;

    private readonly double _interval;
    private double _last = double.NegativeInfinity;

    public TopmostKeeper(double intervalSeconds = DefaultIntervalSeconds)
    {
        // 非正数与 NaN 都退回默认值：间隔设成 0 会变成每帧一次系统调用。
        _interval = double.IsFinite(intervalSeconds) && intervalSeconds > 0
            ? intervalSeconds
            : DefaultIntervalSeconds;
    }

    /// <summary>实际使用的间隔（秒）。供测试与排障断言。</summary>
    public double IntervalSeconds => _interval;

    /// <summary>
    /// 到点返回 <c>true</c>。第一次调用必定返回 <c>true</c>（窗口刚显示时要立刻断言一次）。
    /// <para>
    /// 时钟回退（<paramref name="nowSeconds"/> 小于上次取值）时也返回 <c>true</c> 并重设基准：
    /// 否则差值一直是负数，窗口会一直保持「还不到点」的状态，等于永久停药。
    /// 传 NaN 时返回 <c>true</c> 但不改基准——不确定就多断言一次，不能让一个坏时间戳毁掉后续判定。
    /// </para>
    /// </summary>
    public bool TryTake(double nowSeconds)
    {
        if (double.IsNaN(nowSeconds))
        {
            return true;
        }

        if (nowSeconds >= _last && nowSeconds - _last < _interval)
        {
            return false;
        }

        _last = nowSeconds;
        return true;
    }

    /// <summary>让下一次调用必定返回 <c>true</c>。窗口重新映射或从托盘恢复后使用。</summary>
    public void Reset() => _last = double.NegativeInfinity;
}
