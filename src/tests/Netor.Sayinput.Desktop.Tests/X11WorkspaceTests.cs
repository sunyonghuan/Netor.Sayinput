using System.Runtime.InteropServices;
using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// X11 跨桌面的互操作布局。
/// <para>
/// 这里测的是「送给 Xlib 的字节对不对」，不是「窗口管理器有没有照做」——后者只能在真机上看。
/// 之所以值得单测：这套值写错一位不会有任何异常，只会静默不生效，
/// 而真机上的表现是「切桌面窗口还是不见了」，从现象反推不到具体字段。
/// </para>
/// <para>
/// 期望值全部按 Xlib 的 <c>XClientMessageEvent</c> 结构手算，不从被测代码反推：
/// 断言偏移必须来自协议文档，否则测试只是把错误抄了一遍。
/// </para>
/// </summary>
[TestClass]
public sealed class X11WorkspaceTests
{
    /// <summary>64 位下 <c>XEvent</c> 是 <c>long pad[24]</c> = 192 字节，32 位下 96 字节。</summary>
    private static int XEventSize => IntPtr.Size == 8 ? 192 : 96;

    [TestMethod]
    public void 客户端消息类型号与_Xlib_一致()
    {
        // ClientMessage = 33。写成别的值，XSendEvent 发出去的是一条无人解析的事件，
        // 窗口管理器收下就地丢掉，没有任何反馈。
        var actual = X11Workspace.ClientMessageType;

        Assert.AreEqual(33, actual);
    }

    [TestMethod]
    public void 状态消息的_ADD_与来源标记符合_EWMH()
    {
        var add = X11Workspace.NetWmStateAdd;
        var source = X11Workspace.SourceApplication;

        Assert.AreEqual(1L, (long)add, "_NET_WM_STATE_ADD 必须是 1");
        Assert.AreEqual(1L, (long)source, "source indication 1 才是普通应用");
    }

    [TestMethod]
    public void 事件掩码包含重定向与通知两位()
    {
        // 窗口管理的请求必须发给「重定向所有者」，只发其一会被丢弃。
        var actual = (long)X11Workspace.WmEventMask;

        Assert.AreEqual((1L << 19) | (1L << 20), actual);
    }

    [TestMethod]
    public void 结构大小等于_XEvent_的大小()
    {
        // XSendEvent 拿到指针后按 sizeof(XEvent) 整块拷贝。
        // 少补一块不会立刻出错（读到的栈内容通常不参与解析），但属于越界读，
        // 而且在栈布局变化时可能踩到守卫页。这条断言锁住「补齐正确」。
        var actual = Marshal.SizeOf<X11Workspace.XClientMessageEvent>();

        Assert.AreEqual(XEventSize, actual, "结构必须与 XEvent 等长，否则 XSendEvent 会读过界");
    }

    [TestMethod]
    public void 尾部填充按指针字长缩放()
    {
        // 用 nint 而不是写死 192，32 位平台才能自动减半。
        var actual = Marshal.SizeOf<X11Workspace.XEventTail>();

        Assert.AreEqual(IntPtr.Size == 8 ? 96 : 48, actual);
    }

    [TestMethod]
    public void 字段偏移与_Xlib_结构一致()
    {
        var type = typeof(X11Workspace.XClientMessageEvent);
        var pointer = IntPtr.Size;

        // 前七个字段是 32 位与指针交错，偏移由自然对齐决定。
        Assert.AreEqual(0, Offset(type, nameof(X11Workspace.XClientMessageEvent.Type)));
        Assert.AreEqual(pointer == 8 ? 8 : 4, Offset(type, nameof(X11Workspace.XClientMessageEvent.Serial)));
        Assert.AreEqual(pointer == 8 ? 16 : 8, Offset(type, nameof(X11Workspace.XClientMessageEvent.SendEvent)));
        Assert.AreEqual(pointer == 8 ? 24 : 12, Offset(type, nameof(X11Workspace.XClientMessageEvent.Display)));
        Assert.AreEqual(pointer == 8 ? 32 : 16, Offset(type, nameof(X11Workspace.XClientMessageEvent.Window)));
        Assert.AreEqual(pointer == 8 ? 40 : 20, Offset(type, nameof(X11Workspace.XClientMessageEvent.MessageType)));
        Assert.AreEqual(pointer == 8 ? 48 : 24, Offset(type, nameof(X11Workspace.XClientMessageEvent.Format)));
    }

    [TestMethod]
    public void 数据区从_format_之后对齐开始且连续五个字()
    {
        var type = typeof(X11Workspace.XClientMessageEvent);
        var pointer = IntPtr.Size;
        var dataStart = pointer == 8 ? 56 : 28;

        // data.l[0] 就是第一项：桌面号填这里，状态消息的 action 也填这里。
        // 五项连续是最低要求——Xlib 的联合体里 data 只声明到 l[5]，
        // 少一项会让紧邻的 padding 被误当作 data[4] 的存储。
        Assert.AreEqual(dataStart, Offset(type, nameof(X11Workspace.XClientMessageEvent.Data0)));
        Assert.AreEqual(dataStart + pointer, Offset(type, nameof(X11Workspace.XClientMessageEvent.Data1)));
        Assert.AreEqual(dataStart + (2 * pointer), Offset(type, nameof(X11Workspace.XClientMessageEvent.Data2)));
        Assert.AreEqual(dataStart + (3 * pointer), Offset(type, nameof(X11Workspace.XClientMessageEvent.Data3)));
        Assert.AreEqual(dataStart + (4 * pointer), Offset(type, nameof(X11Workspace.XClientMessageEvent.Data4)));
    }

    [TestMethod]
    public void 顶层状态的原子名逐字符合_EWMH()
    {
        // 原子名写错一个字符，XInternAtom(onlyIfExists: 1) 就返回 0，整条消息静默不发，
        // 而真机上的表现只是“面板还是被盖住”——从现象反推不到是名字写错。
        // 先取到局部变量：MSTEST0032 会把两个常量的断言当成“条件恒真”并报错，
        // 而这里恰恰要锁的就是那个字面量，不能为了绕开分析器而改成别的东西。
        string actual = X11Workspace.NetWmStateAbove;

        Assert.AreEqual("_NET_WM_STATE_ABOVE", actual);
    }

    private static int Offset(Type type, string field) => checked((int)Marshal.OffsetOf(type, field));
}
