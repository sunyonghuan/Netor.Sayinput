using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 出厂 terms.txt 的验收：启用区不得超过 staticMaxTerms，否则多出来的词被静默丢弃。
/// 直接读仓库里的源文件，不用测试输出目录的旧副本。
/// 上限不在这里硬编码，一律取 <see cref="HotwordOptions.StaticMaxTerms"/> 的默认值，
/// 避免「改了配置默认值、忘了改测试常量」导致两边长期不一致。
/// </summary>
[TestClass]
public sealed class StaticTermsFileTests
{
    /// <summary>当前生效上限：来自配置默认值，与出厂 terms.txt 的说明必须一致。</summary>
    private static int StaticMaxTerms => new HotwordOptions().StaticMaxTerms;

    [TestMethod]
    public void EnabledTerms_ShouldNotExceedStaticMaxTerms()
    {
        var terms = Parse(File.ReadAllLines(TermsPath()));

        Assert.IsTrue(
            terms.Count <= StaticMaxTerms,
            $"启用区有 {terms.Count} 个词，超过 staticMaxTerms={StaticMaxTerms}，多出的会被静默丢弃。");
        Assert.IsTrue(terms.Count > 0, "启用区不能为空，否则静态热词完全不生效。");
    }

    [TestMethod]
    public void EnabledTerms_ShouldFillStaticQuota()
    {
        var terms = Parse(File.ReadAllLines(TermsPath()));

        // 出厂种子应当用满份额：留空等于把名额让给历史热词，静态术语的价值就没用上。
        Assert.AreEqual(
            StaticMaxTerms,
            terms.Count,
            $"启用区有 {terms.Count} 个词，但 staticMaxTerms={StaticMaxTerms}。出厂种子应用满份额。");
    }

    [TestMethod]
    public void EnabledTerms_ShouldBeUniqueAndTrimmed()
    {
        var terms = Parse(File.ReadAllLines(TermsPath()));

        CollectionAssert.AllItemsAreUnique(terms, "重复词会占用名额但不起作用。");
        Assert.IsTrue(terms.All(static term => term == term.Trim()), "词条首尾不能有空白。");
        Assert.IsTrue(terms.Any(static term => term == "幂等"), "幂等是本机最容易被听错的词，必须在启用区。");
    }

    [TestMethod]
    public void EnabledTerms_ShouldCoverProductAndProjectVocabulary()
    {
        var terms = Parse(File.ReadAllLines(TermsPath()));

        // 出厂种子曾经清一色是后端术语、产品与项目专有词一个都没有。
        // 这三组是本项目的主要说话场景，缺任何一组都说明种子退回了单一视角。
        AssertGroup(terms, "产品 / 需求分析", "埋点", "原型", "状态机");
        AssertGroup(terms, "本项目专有", "转写", "回填", "热词偏置");
        AssertGroup(terms, "AI / 推理", "显存", "量化", "提示词");
    }

    [TestMethod]
    public void EnabledTerms_ShouldExcludeEverydayWords()
    {
        var terms = Parse(File.ReadAllLines(TermsPath()));

        // 这些是日常用语，ASR 本来就准，占名额反而抬高误触发概率。
        string[] everyday = ["断言", "并发", "委托", "迭代", "灰度", "垃圾回收"];
        foreach (var word in everyday)
        {
            Assert.IsFalse(terms.Contains(word), $"「{word}」是日常词，ASR 基本不会听错，不应占用偏置名额。");
        }
    }

    [TestMethod]
    public void FactoryFile_ShouldSurviveEditorRoundTrip()
    {
        // 设置页只编辑词条、不展示注释；写回时 StaticTermFile 把「首个词条之前的注释」当头部、
        // 「之后的注释」当尾部，词条一律放中间。若把分段标题插在词条之间，
        // 用户保存一次就会被挤到文件末尾，文件结构当场散掉。这里直接拿仓库里的出厂文件跑一遍。
        var original = File.ReadAllText(TermsPath());
        var editorText = StaticTermFile.ToEditorText(original);
        var rewritten = StaticTermFile.FromEditorText(editorText, original);

        var before = Parse(original.Split('\n'));
        var after = Parse(rewritten.Split('\n'));

        CollectionAssert.AreEqual(before, after, "保存往返后词条与顺序发生了变化。");
        Assert.AreEqual(editorText, StaticTermFile.ToEditorText(rewritten), "保存往返后编辑框内容发生了变化，说明读写不幂等。");
    }

    [TestMethod]
    public void FactoryFile_ShouldKeepEveryCommentLine()
    {
        var original = File.ReadAllText(TermsPath());
        var editorText = StaticTermFile.ToEditorText(original);
        var rewritten = StaticTermFile.FromEditorText(editorText, original);

        // 注释是候选池与说明的全部载体，丢一行就少一份可恢复的词。
        CollectionAssert.AreEquivalent(
            CommentLines(original),
            CommentLines(rewritten),
            "保存往返后丢失或重复了注释行。");
    }

    private static void AssertGroup(IReadOnlyList<string> terms, string group, params string[] required)
    {
        var missing = required.Where(word => !terms.Contains(word)).ToArray();
        Assert.AreEqual(
            0,
            missing.Length,
            $"{group}分组缺少这些词：{string.Join('、', missing)}。");
    }

    private static List<string> Parse(IEnumerable<string> lines) =>
        lines.Select(static line => line.Trim())
            .Where(static line => line.Length > 0 && !line.StartsWith('#'))
            .ToList();

    private static List<string> CommentLines(string content) =>
        content.Split('\n')
            .Select(static line => line.TrimEnd('\r').TrimEnd())
            .Where(static line => line.StartsWith('#'))
            .ToList();

    private static string TermsPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "Netor.Sayinput.Desktop", "terms.txt");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("未找到 src/Netor.Sayinput.Desktop/terms.txt，仓库结构或路径已变化。");
    }
}
