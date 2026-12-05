using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 草稿层末尾截断（语音识别/策划/01 §7.4）。草稿是覆盖式快照，说不完就一直长，
/// 而面板正文高度有上限、草稿又不可滚动回读，所以只保留末尾。
/// </summary>
[TestClass]
public sealed class PanelPreviewTextTests
{
    [TestMethod]
    public void 短草稿原样返回()
    {
        Assert.AreEqual("今天下午三点", PanelPreviewText.Tail("今天下午三点"));
    }

    [TestMethod]
    public void 空草稿返回空串而不是省略号()
    {
        Assert.AreEqual(string.Empty, PanelPreviewText.Tail(null));
        Assert.AreEqual(string.Empty, PanelPreviewText.Tail(string.Empty));
    }

    [TestMethod]
    public void 超长草稿只留末尾并前置省略号()
    {
        var text = new string('甲', PanelPreviewText.MaxLength + 20);
        var tail = PanelPreviewText.Tail(text);

        Assert.AreEqual(PanelPreviewText.MaxLength + 1, tail.Length, "省略号占一个字符");
        Assert.IsTrue(tail.StartsWith('…'));
        Assert.IsTrue(tail.EndsWith('甲'), "留下的必须是正在说的最后那几个字");
    }

    [TestMethod]
    public void 截断不切出半个代理对()
    {
        var text = new string('a', 10) + "🙂🙂🙂🙂🙂";

        // 起点恰好落在低位代理上时往后挪一位，否则会得到「…\uDE42🙂…」这种方块。
        var tail = PanelPreviewText.Tail(text, 5);
        Assert.IsFalse(char.IsLowSurrogate(tail[1]), "省略号后面不能以低位代理开头");
    }

    [TestMethod]
    public void 长度取零时不做截断()
    {
        Assert.AreEqual("甲乙", PanelPreviewText.Tail("甲乙", 0));
    }
}
