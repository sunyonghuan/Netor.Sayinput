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
    public void 转写引擎错误带出可执行说明而不是异常类名()
    {
        // 回归背景：面板以前直接把「异常类型名: 消息」贴给用户，屏幕上是
        // 「转写引擎出错：AsrInferenceException: 供应商未能返回识别文本。」。
        // 英文类名对用户没有意义，且会把排查方向带向「程序坏了」。
        var hint = ShellPages.TranscriptionHint("EngineError", "AsrInferenceException: 供应商未能返回识别文本。");

        Assert.IsFalse(hint.Contains("AsrInferenceException", StringComparison.Ordinal), "异常类型名不该出现在界面上");
        StringAssert.Contains(hint, "再说一遍");
    }

    [TestMethod]
    public void 转写引擎错误没有明细时仍给可执行说明()
    {
        var hint = ShellPages.TranscriptionHint("EngineError", null);

        StringAssert.Contains(hint, "日志");
    }

    [TestMethod]
    public void 没听到字与引擎故障的文案不同()
    {
        // 两句修法完全不同：前者再说一遍，后者才会去看日志/设置。
        // 回归背景：空转写被归进 EngineError，面板让用户去查运行日志，而真实原因只是这句太短。
        var noSpeech = ShellPages.TranscriptionHint("NoSpeech", "0.32 秒");
        var engine = ShellPages.TranscriptionHint("EngineError", "推理引擎未就绪。");

        Assert.AreNotEqual(noSpeech, engine);
        StringAssert.Contains(noSpeech, "再说");
        Assert.IsFalse(noSpeech.Contains("引擎", StringComparison.Ordinal), "没听到字不是引擎故障，不该这么说");
        Assert.IsFalse(noSpeech.Contains("日志", StringComparison.Ordinal), "让用户查日志会带偏排查方向");
    }

    [TestMethod]
    public void 已知引擎原因翻成中文说明()
    {
        StringAssert.Contains(ShellPages.FriendlyEngineError("AsrInferenceException: 线上服务未配置 API Key。"), "API Key");
        StringAssert.Contains(ShellPages.FriendlyEngineError("AsrInferenceException: 线上请求超时（30 秒）。"), "超时");
        StringAssert.Contains(ShellPages.FriendlyEngineError("AsrInferenceException: 推理引擎未就绪。"), "预热");
        StringAssert.Contains(ShellPages.FriendlyEngineError("AsrInferenceException: 进程内模型还没加载。"), "预热");
    }

    [TestMethod]
    public void 鉴权失败与连不上给出不同排查方向()
    {
        // 回归背景：握手 401 曾被映射成 1001，面板提示「检查地址、网络或代理」，
        // 而真实原因是 API Key 漏了 sk-ws- 前缀。两条文案必须能分开，否则修的方向就是错的。
        var auth = ShellPages.FriendlyEngineError("AsrInferenceException: 语音服务鉴权失败，请检查 API Key");
        var connect = ShellPages.FriendlyEngineError("AsrInferenceException: 无法连接语音服务");

        Assert.AreNotEqual(auth, connect);
        StringAssert.Contains(auth, "密钥");
        Assert.IsFalse(auth.Contains("网络", StringComparison.Ordinal), "鉴权失败不该让用户去查网络");
        Assert.IsFalse(auth.Contains("日志", StringComparison.Ordinal), "已知原因不该只丢一句看日志");
        StringAssert.Contains(connect, "网络");
    }

    [TestMethod]
    public void 未知引擎原因只引导看日志且不泄露类型名()
    {
        var friendly = ShellPages.FriendlyEngineError("AsrLoadException: 找不到显卡 Vulkan1。");

        StringAssert.Contains(friendly, "日志");
        Assert.IsFalse(friendly.Contains("AsrLoadException", StringComparison.Ordinal));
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
