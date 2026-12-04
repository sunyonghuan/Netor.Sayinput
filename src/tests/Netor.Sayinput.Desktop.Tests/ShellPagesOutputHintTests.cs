using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 回填失败的用户可见文案。回归背景：Wayland 下自动粘贴必然不可用，文本其实已经进了剪贴板，
/// 但面板只说「发送失败，请手动复制」，用户会以为复制也失败了；剪贴板工具缺失时又说
/// 「找不到目标输入框」，把排查方向带到焦点上。两种失败必须说出不同的下一步动作。
/// </summary>
[TestClass]
public sealed class ShellPagesOutputHintTests
{
    [TestMethod]
    public void 没有失败时不给文案()
    {
        Assert.AreEqual(string.Empty, ShellPages.OutputHint(null, copied: false));
    }

    [TestMethod]
    public void 已复制时明确告诉用户去粘贴()
    {
        var hint = ShellPages.OutputHint(InjectOutcome.SendInputFailed, copied: true);

        StringAssert.Contains(hint, "已复制");
        StringAssert.Contains(hint, "粘贴");
        Assert.IsFalse(hint.Contains("发送失败", StringComparison.Ordinal), "文本已经在剪贴板里，不该说发送失败");
    }

    [TestMethod]
    public void 找不到目标框且已复制时也说明已复制()
    {
        var hint = ShellPages.OutputHint(InjectOutcome.TargetNotFound, copied: true);

        StringAssert.Contains(hint, "已复制");
    }

    [TestMethod]
    public void 剪贴板本身不可用时提示装工具()
    {
        var hint = ShellPages.OutputHint(InjectOutcome.ClipboardFailed, copied: false);

        // Linux 上这是唯一可执行的下一步，具体工具名必须出现在文案里。
        StringAssert.Contains(hint, "wl-clipboard");
        StringAssert.Contains(hint, "xclip");
    }

    [TestMethod]
    public void 缓冲为空与找不到窗口的文案不同()
    {
        var empty = ShellPages.OutputHint(InjectOutcome.NothingToSend, copied: false);
        var missing = ShellPages.OutputHint(InjectOutcome.TargetNotFound, copied: false);

        Assert.AreNotEqual(empty, missing);
        StringAssert.Contains(empty, "缓冲");
    }

    [TestMethod]
    public void 转写引擎错误带出真实原因()
    {
        var hint = ShellPages.TranscriptionHint("EngineError", "AsrInferenceException: 供应商未能返回识别文本。");

        StringAssert.Contains(hint, "AsrInferenceException");
        StringAssert.Contains(hint, "供应商未能返回识别文本");
    }

    [TestMethod]
    public void 转写引擎错误没有明细时仍给可执行说明()
    {
        var hint = ShellPages.TranscriptionHint("EngineError", null);

        StringAssert.Contains(hint, "日志");
    }

    [TestMethod]
    public void 门户未授权时指出要去系统弹窗允许()
    {
        var hint = ShellPages.OutputHint(InjectOutcome.PortalPermissionRequired, copied: true);

        StringAssert.Contains(hint, "授权");
        StringAssert.Contains(hint, "已复制");
    }

    [TestMethod]
    public void 门户未授权与发送失败的文案不同()
    {
        // 两者修法完全不同：前者去授权，后者查桌面环境。共用一句就无法指导用户。
        var portal = ShellPages.OutputHint(InjectOutcome.PortalPermissionRequired, copied: false);
        var send = ShellPages.OutputHint(InjectOutcome.SendInputFailed, copied: false);

        Assert.AreNotEqual(portal, send);
        StringAssert.Contains(portal, "Wayland");
    }
}
