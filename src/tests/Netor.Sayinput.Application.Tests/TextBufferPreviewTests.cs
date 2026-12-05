using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

/// <summary>
/// 未定稿草稿（<c>PanelSnapshot.PreviewText</c>）与三段缓冲的隔离（L1 AC-3、AC-5）。
/// <para>
/// 要守住的四条：草稿不进 <see cref="ITextBufferService.GetFinalText"/>、不参与整理、
/// 不触发命令词，且终稿落缓冲与草稿清空在同一次调用里完成（不能闪空）。
/// </para>
/// </summary>
[TestClass]
public sealed class TextBufferPreviewTests
{
    [TestMethod]
    public void Publish_只覆盖不拼接()
    {
        var buffer = NewBuffer();

        buffer.Publish(new TranscriptionPreview { Draft = "今天下午三点", SegmentId = 0 });
        Assert.AreEqual("今天下午三点", buffer.Snapshot().PreviewText);

        // 第二次快照覆盖第一次：供应商给的是整段快照，累加会得到「今天下午三点今天下午三点开会」。
        buffer.Publish(new TranscriptionPreview { Draft = "今天下午三点开会", SegmentId = 0 });
        Assert.AreEqual("今天下午三点开会", buffer.Snapshot().PreviewText);
    }

    [TestMethod]
    public void 草稿不进入终稿也不进入面板正文()
    {
        var buffer = NewBuffer();
        buffer.Publish(new TranscriptionPreview { Draft = "还在说的前半句", SegmentId = 0 });

        var snapshot = buffer.Snapshot();
        Assert.AreEqual("还在说的前半句", snapshot.PreviewText, "草稿要能显示");
        Assert.IsTrue(snapshot.IsPreviewing);
        Assert.AreEqual(string.Empty, buffer.GetFinalText(), "草稿不是结果，不进缓冲");
        Assert.AreEqual(string.Empty, snapshot.RawPreview, "草稿不能混进已落缓冲的正文");
        Assert.IsTrue(snapshot.IsEmpty, "IsEmpty 只看已定文本，否则胶囊会在说完之前跳成待发送态");
    }

    [TestMethod]
    public void 只有发送两字的草稿不触发命令词()
    {
        var buffer = NewBuffer();
        buffer.Publish(new TranscriptionPreview { Draft = "发送", SegmentId = 0 });

        // 命令词只读终稿：草稿里出现「发送」不能变成一次真实的发送动作。
        Assert.AreEqual(VoiceCommand.None, CommandMatcher.Match(buffer.GetFinalText(), new AppOptions().Commands));
    }

    [TestMethod]
    public void 终稿落缓冲时同一把锁里清掉草稿()
    {
        var buffer = NewBuffer();
        buffer.Publish(new TranscriptionPreview { Commit = "今天下午三点开会", SegmentId = 1 });

        buffer.Add("今天下午三点开会");

        var snapshot = buffer.Snapshot();
        Assert.AreEqual("今天下午三点开会", snapshot.RawPreview, "终稿已经进缓冲");
        Assert.AreEqual(string.Empty, snapshot.PreviewText, "草稿必须同时消失，否则会重复显示两遍");
        Assert.IsFalse(snapshot.IsPreviewing);
    }

    [TestMethod]
    public void Complete_清空草稿但保留已定文本()
    {
        var buffer = NewBuffer();
        buffer.Add("前一句");
        buffer.Publish(new TranscriptionPreview { Draft = "后一句只说了一半", SegmentId = 1 });

        buffer.Complete();

        Assert.AreEqual(string.Empty, buffer.Snapshot().PreviewText);
        Assert.AreEqual("前一句", buffer.GetFinalText(), "收尾预览不能动已经进缓冲的文字");
    }

    [TestMethod]
    public void 清空与替换全文都会丢弃草稿()
    {
        var buffer = NewBuffer();
        buffer.Publish(new TranscriptionPreview { Draft = "半句", SegmentId = 0 });
        buffer.Clear();
        Assert.AreEqual(string.Empty, buffer.Snapshot().PreviewText);

        buffer.Publish(new TranscriptionPreview { Draft = "又半句", SegmentId = 0 });
        buffer.ReplaceAll("已确认的文本");
        Assert.AreEqual(string.Empty, buffer.Snapshot().PreviewText);
        Assert.AreEqual("已确认的文本", buffer.GetFinalText());
    }

    [TestMethod]
    public void 草稿不参与整理()
    {
        var buffer = NewBuffer();
        buffer.Publish(new TranscriptionPreview { Draft = "只说不写的半句", SegmentId = 0 });

        // 缓冲里没有任何已定文本，整理应当直接返回空，而不是把草稿拿去改写。
        Assert.AreEqual(string.Empty, buffer.PolishAsync(PolishMode.Light, CancellationToken.None)
            .GetAwaiter().GetResult().Text);
    }

    private static TextBufferService NewBuffer() =>
        new(new NoopPolishEngine(), new AppOptions());

    private sealed class NoopPolishEngine : IPolishEngine
    {
        public bool IsAvailable => true;

        public Task WarmupAsync(CancellationToken ct) => Task.CompletedTask;

        public Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct) =>
            Task.FromResult(new PolishResult { Text = text, Mode = mode });

        public Task<string> ExtractAsync(string text, string systemPrompt, int maxTokens, CancellationToken ct) =>
            Task.FromResult(text);

        public Task<string> ReminderChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct) =>
            Task.FromResult(string.Empty);
    }
}
