using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 助手回复字幕在玻璃面板上的展示回归（「助手对话时玻璃面板不显示 AI 回复文字」缺陷）。
/// <para>
/// 与 <see cref="ShellAssistantCapsuleTests"/> 同一个测试类（partial），共用其夹具：
/// 助手通话期间主状态机停在 <c>Sleeping</c>，这里锁住字幕到达公开属性、上屏到面板草稿层、
/// 新回合不累积上一回合、通话结束清空。
/// </para>
/// </summary>
public sealed partial class ShellAssistantCapsuleTests
{
    private static AssistantCaption Caption(string text, string turn = "t00000001", bool isFinal = false) =>
        new("s1", "r00000001", turn, text, isFinal, DateTimeOffset.Now);

    [TestMethod]
    public async Task 助手字幕_到达公开属性并上屏到面板草稿层()
    {
        var (shell, _) = Create(isActive: true);
        shell.Tick();
        Assert.IsFalse(shell.IsAssistantCaptionVisible, "还没有字幕时不应可见");

        var textChanges = 0;
        var previewChanges = 0;
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.AssistantCaptionText)) textChanges++;
            if (e.PropertyName == nameof(ShellViewModel.PreviewText)) previewChanges++;
        };

        await shell.OnAssistantCaption(Caption("你好，今天"));
        Assert.AreEqual(string.Empty, shell.AssistantCaptionText, "回调线程只写快照，上屏由 Tick 完成");
        shell.Tick();

        Assert.AreEqual("你好，今天", shell.AssistantCaptionText);
        Assert.IsTrue(shell.IsAssistantCaptionVisible);
        Assert.IsTrue(shell.IsPreviewing, "字幕要借草稿层显示：面板只绑定了 PreviewText");
        Assert.AreEqual("你好，今天", shell.PreviewText);
        Assert.AreEqual(1, textChanges, "同一快照只通知一次");
        Assert.AreEqual(1, previewChanges);
        Assert.IsTrue(shell.IsPanelVisible, "通话中字幕必须让面板可见");
        Assert.IsFalse(shell.HasPanelContent, "字幕不进听写缓冲，不能变成可发送内容");
    }

    [TestMethod]
    public async Task 助手字幕_同回合终稿替换草稿_重复Tick不重复通知()
    {
        var (shell, _) = Create(isActive: true);
        shell.Tick();

        await shell.OnAssistantCaption(Caption("你好，今天", isFinal: false));
        shell.Tick();
        await shell.OnAssistantCaption(Caption("你好，今天天气不错。", isFinal: true));
        shell.Tick();

        Assert.AreEqual("你好，今天天气不错。", shell.AssistantCaptionText);
        Assert.AreEqual("你好，今天天气不错。", shell.PreviewText, "终稿应替换同一回合的草稿");

        var changes = 0;
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.AssistantCaptionText)) changes++;
        };
        shell.Tick();
        shell.Tick();
        Assert.AreEqual(0, changes, "没有新字幕的 Tick 不得重复广播");
    }

    [TestMethod]
    public async Task 助手字幕_新回合清空上一回合文字()
    {
        var (shell, _) = Create(isActive: true);
        shell.Tick();

        await shell.OnAssistantCaption(Caption("第一回合的回复", turn: "t00000001", isFinal: true));
        shell.Tick();
        Assert.AreEqual("第一回合的回复", shell.AssistantCaptionText);

        await shell.OnAssistantCaption(Caption("第二", turn: "t00000002"));
        shell.Tick();

        Assert.AreEqual("第二", shell.AssistantCaptionText, "新回合从新文字重新开始，不与上一回合拼接");
        Assert.AreEqual("第二", shell.PreviewText);
    }

    [TestMethod]
    public async Task 助手字幕_通话结束清空()
    {
        var (shell, assistant) = Create(isActive: true);
        shell.Tick();
        await shell.OnAssistantCaption(Caption("再见", isFinal: true));
        shell.Tick();
        Assert.IsTrue(shell.IsAssistantCaptionVisible);

        assistant.IsActive = false;
        shell.Tick();

        Assert.AreEqual(string.Empty, shell.AssistantCaptionText, "挂断后玻璃里不能还挂着上一轮回复");
        Assert.IsFalse(shell.IsAssistantCaptionVisible);
        Assert.IsFalse(shell.IsPreviewing, "草稿层随之退场");
        Assert.AreEqual(string.Empty, shell.PreviewText);
    }

    [TestMethod]
    public async Task 助手字幕_超长回复按草稿规则裁尾()
    {
        var (shell, _) = Create(isActive: true);
        shell.Tick();

        var longText = new string('甲', Shell.PanelPreviewText.MaxLength + 40);
        await shell.OnAssistantCaption(Caption(longText, isFinal: true));
        shell.Tick();

        Assert.AreEqual(longText, shell.AssistantCaptionText, "公开属性保留完整文字");
        Assert.AreEqual(Shell.PanelPreviewText.MaxLength + 1, shell.PreviewText.Length, "面板显示与听写草稿同样裁尾");
    }

    [TestMethod]
    public async Task 助手字幕_非通话期间到达则不显示()
    {
        var (shell, _) = Create(isActive: false);
        shell.Tick();

        await shell.OnAssistantCaption(Caption("迟到的字幕"));
        shell.Tick();

        Assert.AreEqual(string.Empty, shell.AssistantCaptionText, "没有活跃通话时字幕不得上屏");
        Assert.IsFalse(shell.IsAssistantCaptionVisible);
        Assert.IsFalse(shell.IsPreviewing);
    }
}
