using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// X11 装饰策略解析。回归背景：双层标题栏的修法只能靠真机窗口管理器确认，
/// 而仓库里没有可自动跑的窗口管理器环境，因此至少要把「策略解析」钉死，
/// 让真机排障时能确定本进程用的是哪一套装饰。
/// </summary>
[TestClass]
public sealed class X11DecorationPolicyTests
{
    [TestMethod]
    public void 未配置时由Avalonia接管装饰()
    {
        Assert.AreEqual(X11DecorationMode.Drawn, X11DecorationPolicy.Resolve(null));
        Assert.AreEqual(X11DecorationMode.Drawn, X11DecorationPolicy.Resolve(string.Empty));
        Assert.AreEqual(X11DecorationMode.Drawn, X11DecorationPolicy.Resolve("   "));
    }

    [TestMethod]
    public void 显式关闭时交回窗口管理器()
    {
        foreach (var value in new[] { "0", "false", "FALSE", "system", "System" })
        {
            Assert.AreEqual(
                X11DecorationMode.System,
                X11DecorationPolicy.Resolve(value),
                "值 " + value + " 应解析为交回窗口管理器");
        }
    }

    [TestMethod]
    public void 其它取值保持默认()
    {
        foreach (var value in new[] { "1", "true", "drawn", "yes" })
        {
            Assert.AreEqual(
                X11DecorationMode.Drawn,
                X11DecorationPolicy.Resolve(value),
                "值 " + value + " 应保持默认的 Avalonia 接管装饰");
        }
    }

    [TestMethod]
    public void 装饰接管开关与策略一致()
    {
        Assert.IsTrue(X11DecorationPolicy.UsesDrawnDecorations(X11DecorationMode.Drawn));
        Assert.IsFalse(X11DecorationPolicy.UsesDrawnDecorations(X11DecorationMode.System));
    }
}
