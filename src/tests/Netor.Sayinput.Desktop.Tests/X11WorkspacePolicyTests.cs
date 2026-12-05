using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// X11 跨工作区策略。
/// <para>
/// 只测能脱离平台验证的部分：取值解析与三个判定函数。真正的消息发送需要 X 显示服务，
/// 那部分在策划 02 里列为真机验收项，不用假测试铺成"已验证"。
/// </para>
/// <para>
/// 期望值依据实测：Mint 22.3 / Cinnamon / muffin 不采纳粘性请求，只有具体桌面号生效，
/// 所以默认必须是 <see cref="X11WorkspaceMode.Follow"/>。
/// </para>
/// </summary>
[TestClass]
public sealed class X11WorkspacePolicyTests
{
    [TestMethod]
    public void 未设置时默认跟随当前桌面()
    {
        // 默认跟随：muffin 上粘性无效，只有搬家能真的让窗口跟着走。
        Assert.AreEqual(X11WorkspaceMode.Follow, X11WorkspacePolicy.Resolve(null));
        Assert.AreEqual(X11WorkspaceMode.Follow, X11WorkspacePolicy.Resolve(""));
        Assert.AreEqual(X11WorkspaceMode.Follow, X11WorkspacePolicy.Resolve("   "));
    }

    [TestMethod]
    public void 显式关闭可以回到旧行为()
    {
        // 与 SAYINPUT_X11_CSD 一样，关掉的写法要宽容：排障时随手敲哪个都该生效。
        foreach (var value in new[] { "0", "false", "FALSE", "False", "off", "OFF", "none" })
        {
            Assert.AreEqual(
                X11WorkspaceMode.Off,
                X11WorkspacePolicy.Resolve(value),
                $"取值 {value} 应当表示关闭");
        }
    }

    [TestMethod]
    public void 显式写_sticky_才走纯粘性()
    {
        // 留给确认支持 _NET_WM_STATE_STICKY 的窗口管理器；默认不走这条。
        foreach (var value in new[] { "sticky", "STICKY", "Sticky", "  sticky  " })
        {
            Assert.AreEqual(
                X11WorkspaceMode.Sticky,
                X11WorkspacePolicy.Resolve(value),
                $"取值 {value} 应当走纯粘性");
        }
    }

    [TestMethod]
    public void 认不出的取值按默认跟随处理()
    {
        // 只有明确写"关"或"sticky"才改变行为，其余不静默失效。
        foreach (var value in new[] { "1", "true", "on", "yes", "随便什么" })
        {
            Assert.AreEqual(
                X11WorkspaceMode.Follow,
                X11WorkspacePolicy.Resolve(value),
                $"取值 {value} 应当按默认的跟随处理");
        }
    }

    [TestMethod]
    public void 只有关闭时完全不碰_X11()
    {
        Assert.IsTrue(X11WorkspacePolicy.ShouldApply(X11WorkspaceMode.Follow));
        Assert.IsTrue(X11WorkspacePolicy.ShouldApply(X11WorkspaceMode.Sticky));
        Assert.IsFalse(X11WorkspacePolicy.ShouldApply(X11WorkspaceMode.Off));
    }

    [TestMethod]
    public void 开启时都先发粘性请求()
    {
        // Follow 也发：支持的窗口管理器会直接采纳，跟随逻辑随后读到 0xFFFFFFFF 自动让路。
        Assert.IsTrue(X11WorkspacePolicy.ShouldRequestSticky(X11WorkspaceMode.Follow));
        Assert.IsTrue(X11WorkspacePolicy.ShouldRequestSticky(X11WorkspaceMode.Sticky));
        Assert.IsFalse(X11WorkspacePolicy.ShouldRequestSticky(X11WorkspaceMode.Off));
    }

    [TestMethod]
    public void 只有跟随模式才搬窗口()
    {
        Assert.IsTrue(X11WorkspacePolicy.ShouldFollow(X11WorkspaceMode.Follow));
        Assert.IsFalse(X11WorkspacePolicy.ShouldFollow(X11WorkspaceMode.Sticky));
        Assert.IsFalse(X11WorkspacePolicy.ShouldFollow(X11WorkspaceMode.Off));
    }

    [TestMethod]
    public void 交给_Xlib_的低三十二位全为_1()
    {
        // 真正会出错的地方不是常量本身，而是它传给 Xlib 时的位宽：
        // format 32 的属性只看低 32 位，32 位 nint 上这个值会变成负数。
        // 这里锁住「低 32 位全为 1」这个不变式，两种字长下都必须成立。
        var desktop = unchecked((long)(nint)X11WorkspacePolicy.AllDesktops);
        var low32 = (uint)(desktop & 0xFFFFFFFFL);

        Assert.AreEqual(uint.MaxValue, low32, "低 32 位必须全为 1，否则桌面号会被读成一个普通数字");
    }
}
