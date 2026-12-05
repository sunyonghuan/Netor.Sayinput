using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// X11 跨工作区策略。
/// <para>
/// 只测能脱离平台验证的部分：取值解析与目标值。真正的属性写入需要 X 显示服务，
/// 本会话不具备——那部分在策划 02 §6 里列为真机验收项，不用假测试铺成"已验证"。
/// </para>
/// </summary>
[TestClass]
public sealed class X11WorkspacePolicyTests
{
    [TestMethod]
    public void 未设置时默认钉到所有桌面()
    {
        // 默认 Sticky：绝大多数用户想要的就是这个，且失败时静默、不影响主流程。
        Assert.AreEqual(X11WorkspaceMode.Sticky, X11WorkspacePolicy.Resolve(null));
        Assert.AreEqual(X11WorkspaceMode.Sticky, X11WorkspacePolicy.Resolve(""));
        Assert.AreEqual(X11WorkspaceMode.Sticky, X11WorkspacePolicy.Resolve("   "));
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
    public void 其它取值都按开启处理()
    {
        // 只有明确写"关"才关：认不出的值按默认值走，不静默失效。
        foreach (var value in new[] { "1", "true", "sticky", "on", "yes", "随便什么" })
        {
            Assert.AreEqual(
                X11WorkspaceMode.Sticky,
                X11WorkspacePolicy.Resolve(value),
                $"取值 {value} 应当按默认的开启处理");
        }
    }

    [TestMethod]
    public void 取值前后空白不影响判定()
    {
        Assert.AreEqual(X11WorkspaceMode.Off, X11WorkspacePolicy.Resolve("  off  "));
        Assert.AreEqual(X11WorkspaceMode.Sticky, X11WorkspacePolicy.Resolve(" sticky "));
    }

    [TestMethod]
    public void 只有开启时才写入属性()
    {
        Assert.IsTrue(X11WorkspacePolicy.ShouldApply(X11WorkspaceMode.Sticky));
        Assert.IsFalse(X11WorkspacePolicy.ShouldApply(X11WorkspaceMode.Off));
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
