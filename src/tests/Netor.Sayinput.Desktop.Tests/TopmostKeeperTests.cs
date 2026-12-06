using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 置顶重申节流。
/// <para>
/// 只测能脱离平台验证的部分：什么时候该再断言一次。真的把窗口放回顶层需要窗口句柄与窗口管理器，
/// 那部分列为真机验收项，不在这里假装验证过——真机上失败的表现是「还是被盖住」，
/// 与节流算错的表现（一直不重申 / 每帧都重申）完全不同，必须分开验证。
/// </para>
/// </summary>
[TestClass]
public sealed class TopmostKeeperTests
{
    [TestMethod]
    public void 首次调用立刻生效()
    {
        // 窗口刚显示时要马上断言一次，不能等满一个间隔。
        // 初值用 -∞ 而不是 0：帧时钟从 0 开始时，用 0 做基准会让第一帧就被判成「还不到点」。
        var keeper = new TopmostKeeper();
        Assert.IsTrue(keeper.TryTake(0));
    }

    [TestMethod]
    public void 间隔内不重复生效()
    {
        var keeper = new TopmostKeeper(0.5);
        Assert.IsTrue(keeper.TryTake(10));
        Assert.IsFalse(keeper.TryTake(10.1), "0.1 秒后不该再断言");
        Assert.IsFalse(keeper.TryTake(10.49), "0.49 秒后仍不该断言");
    }

    [TestMethod]
    public void 到点后再次生效()
    {
        var keeper = new TopmostKeeper(0.5);
        Assert.IsTrue(keeper.TryTake(10));
        Assert.IsTrue(keeper.TryTake(10.5));
        Assert.IsFalse(keeper.TryTake(10.6));
        Assert.IsTrue(keeper.TryTake(11));
    }

    [TestMethod]
    public void 时钟回退不会永久停摆()
    {
        // 帧时钟理论上单调，但这里用的是会话累计秒数，重建窗口或重进会话都可能让它变小。
        // 差值恒为负的话判定永远是「还不到点」，等于永久停药——比多断言一次糟得多。
        var keeper = new TopmostKeeper(0.5);
        Assert.IsTrue(keeper.TryTake(100));
        Assert.IsTrue(keeper.TryTake(2), "时钟回退要当作到点，并重设基准");
        Assert.IsFalse(keeper.TryTake(2.1), "重设基准后仍按新基准节流");
        Assert.IsTrue(keeper.TryTake(2.5));
    }

    [TestMethod]
    public void 重置后下一次必定生效()
    {
        // 面板隐藏再显示：中间可能过了很久，也可能只过一帧（快速连按），
        // 两种情况都必须立刻断言，否则重新出现的第一帧就可能是被盖住的。
        var keeper = new TopmostKeeper(10);
        Assert.IsTrue(keeper.TryTake(5));
        Assert.IsFalse(keeper.TryTake(5.1));
        keeper.Reset();
        Assert.IsTrue(keeper.TryTake(5.2));
    }

    [TestMethod]
    public void 坏间隔退回默认值()
    {
        // 0 或负数会变成每帧一次系统调用；NaN 会让所有比较都为 false，判定直接失效。
        foreach (var bad in new[] { 0.0, -1.0, double.NaN, double.PositiveInfinity })
        {
            var keeper = new TopmostKeeper(bad);
            Assert.AreEqual(
                TopmostKeeper.DefaultIntervalSeconds,
                keeper.IntervalSeconds,
                $"间隔 {bad} 应退回默认值");
        }
    }

    [TestMethod]
    public void 坏时间戳不影响后续判定()
    {
        // NaN 时间戳直接放过一次（不确定就多断言一次），但不能污染基准：
        // 若把 _last 记成 NaN，之后每次比较都是 false，节流就永久失效，变成每帧一次系统调用。
        var keeper = new TopmostKeeper(0.5);
        Assert.IsTrue(keeper.TryTake(1));
        Assert.IsTrue(keeper.TryTake(double.NaN));
        Assert.IsFalse(keeper.TryTake(1.1), "NaN 不该改基准，1 秒起步的节流仍要成立");
        Assert.IsTrue(keeper.TryTake(1.5));
    }
}
