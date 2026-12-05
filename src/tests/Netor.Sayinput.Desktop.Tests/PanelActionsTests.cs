using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 面板底部动作区（发送 / 整理 / 清空 / 复制）的显隐规则。
/// <para>
/// 基准是原型 <c>docs/界面原型/胶囊与面板动效.html</c> 的连续播放脚本：
/// 那四个按钮只在「整理完成、回到聆听且缓冲有终稿」这一帧出现
/// （<c>setState('ready','none',…)</c>），
/// 说话、转写、整理、回填四个进行中的阶段都不出按钮。
/// </para>
/// <para>
/// 这条规则被写错过两次：第一次只判「手里有字」，于是说话阶段第一句出字后按钮就冒出来了；
/// 第二次是只判「有字 + 不在处理中」，于是转写结束还没整理的那一段也会给出「发送」。
/// 现在判据是「本轮已产出终稿」（<c>hasFinal</c>）。
/// </para>
/// </summary>
[TestClass]
public sealed class PanelActionsTests
{
    [TestMethod]
    public void 说话中不显示按钮()
    {
        Assert.IsFalse(
            PanelActions.ShouldShow(hasContent: true, editing: false, AppState.Listening, speaking: true, hasFinal: true),
            "原型 speaking 阶段不出按钮，哪怕上一轮已有终稿");
    }

    [TestMethod]
    public void 转写整理回填都不显示按钮()
    {
        foreach (var state in new[] { AppState.Transcribing, AppState.Polishing, AppState.Injecting })
        {
            Assert.IsFalse(
                PanelActions.ShouldShow(hasContent: true, editing: false, state, speaking: false, hasFinal: true),
                $"{state} 期间文本还在变，不该给可发送的错觉");
        }
    }

    [TestMethod]
    public void 整理完成且有终稿才显示按钮()
    {
        Assert.IsTrue(
            PanelActions.ShouldShow(hasContent: true, editing: false, AppState.Listening, speaking: false, hasFinal: true),
            "原型「待发送」态正是这一帧");
        Assert.IsTrue(
            PanelActions.ShouldShow(hasContent: true, editing: false, AppState.Sleeping, speaking: false, hasFinal: true));
    }

    [TestMethod]
    public void 只有转写原文没有终稿时不显示按钮()
    {
        // 转写结束、还没整理：状态是 Listening、缓冲里也有字，但手里只是口语原文。
        // 这时给「发送」等于让用户把没整理的内容投出去。
        Assert.IsFalse(
            PanelActions.ShouldShow(hasContent: true, editing: false, AppState.Listening, speaking: false, hasFinal: false),
            "没整理过的原文不该被当成可发送的终稿");
    }

    [TestMethod]
    public void 没有内容就不显示按钮()
    {
        // 没有字时四个按钮都无事可做，早前一律显示会把空面板撑高。
        Assert.IsFalse(
            PanelActions.ShouldShow(hasContent: false, editing: false, AppState.Listening, speaking: false, hasFinal: false));
    }

    [TestMethod]
    public void 编辑态不显示按钮()
    {
        Assert.IsFalse(
            PanelActions.ShouldShow(hasContent: true, editing: true, AppState.Listening, speaking: false, hasFinal: true),
            "编辑框自己占位，按钮会把面板撑得更高");
    }

    [TestMethod]
    public void 发送失败或复制降级后重新给出按钮()
    {
        // 事务结束后状态回到聆听、缓冲里仍有终稿，此时必须能再次复制。
        // 失败本身不改状态机形态，所以这里只要验证「非处理态 + 有终稿」就成立。
        Assert.IsTrue(
            PanelActions.ShouldShow(hasContent: true, editing: false, AppState.Listening, speaking: false, hasFinal: true));
    }

    [TestMethod]
    public void 缺省不传终稿标志时不显示按钮()
    {
        // 显式锁住默认值：任何调用点漏传 hasFinal 都应该「不显示」而不是「显示」。
        Assert.IsFalse(
            PanelActions.ShouldShow(hasContent: true, editing: false, AppState.Listening, speaking: false));
    }
}
