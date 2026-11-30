using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 静态术语表的文本往返：界面文本 ↔ 文件内容。
/// 关键约束：保存不能丢注释（候选池就在注释里），并且反复读写结果必须稳定。
/// </summary>
[TestClass]
public sealed class StaticTermFileTests
{
    [TestMethod]
    public void Parse_SkipsCommentsAndBlankLines()
    {
        var actual = StaticTermFile.Parse("# 头注释\n\n甲\n  # 缩进注释\n乙  \n");

        CollectionAssert.AreEqual(new[] { "甲", "乙" }, actual.ToArray());
    }

    [TestMethod]
    public void Parse_DeduplicatesKeepingFirstOrder()
    {
        var actual = StaticTermFile.Parse("甲\n乙\n甲\n");

        CollectionAssert.AreEqual(new[] { "甲", "乙" }, actual.ToArray());
    }

    [TestMethod]
    public void Parse_KeepsCommaInsideLine()
    {
        // 文件里一整行就是一个词，不能按逗号再切。
        var actual = StaticTermFile.Parse("发送, 提交\n");

        CollectionAssert.AreEqual(new[] { "发送, 提交" }, actual.ToArray());
    }

    [TestMethod]
    public void ToEditorText_ReturnsOnlyTerms()
    {
        var text = StaticTermFile.ToEditorText("# 注释\n甲\n# 候选\n# 乙\n丙\n");

        Assert.AreEqual("甲\n丙", text);
    }

    [TestMethod]
    public void ToEditorText_EmptyOrNull_ReturnsEmptyString()
    {
        Assert.AreEqual("", StaticTermFile.ToEditorText(null));
        Assert.AreEqual("", StaticTermFile.ToEditorText(""));
        Assert.AreEqual("", StaticTermFile.ToEditorText("# 只有注释\n"));
    }

    [TestMethod]
    public void Normalize_SplitsOnCommaAndDunhaoWithinLine()
    {
        var actual = StaticTermFile.Normalize("幂等, 灰度、熔断；断言;回滚\n反序列化");

        CollectionAssert.AreEqual(new[] { "幂等", "灰度", "熔断", "断言", "回滚", "反序列化" }, actual.ToArray());
    }

    [TestMethod]
    public void Normalize_IgnoresCommentLinesAndDuplicates()
    {
        var actual = StaticTermFile.Normalize("# 幂等\n幂等\n幂等\n");

        CollectionAssert.AreEqual(new[] { "幂等" }, actual.ToArray());
    }

    [TestMethod]
    public void FromEditorText_PreservesHeaderAndTailComments()
    {
        const string existing = "# 头部说明\n甲\n\n# ---- 候选池 ----\n# 乙\n";
        var content = StaticTermFile.FromEditorText("甲\n丙", existing);

        StringAssert.Contains(content, "# 头部说明");
        StringAssert.Contains(content, "# ---- 候选池 ----");
        StringAssert.Contains(content, "# 乙");
        CollectionAssert.AreEqual(new[] { "甲", "丙" }, StaticTermFile.Parse(content).ToArray());
    }

    [TestMethod]
    public void FromEditorText_NoExistingContent_UsesDefaultHeader()
    {
        var content = StaticTermFile.FromEditorText("甲", null);

        StringAssert.StartsWith(content, "# Sayinput 静态术语");
        CollectionAssert.AreEqual(new[] { "甲" }, StaticTermFile.Parse(content).ToArray());
    }

    [TestMethod]
    public void FromEditorText_EmptyEditor_WritesOnlyHeader()
    {
        var content = StaticTermFile.FromEditorText("", null);

        Assert.AreEqual(0, StaticTermFile.Parse(content).Count);
        StringAssert.StartsWith(content, "# Sayinput 静态术语");
    }

    [TestMethod]
    public void RoundTrip_IsIdempotent()
    {
        // 读出来再写回去，第二次读到的词条与第一次一致，且不会逐次膨胀。
        const string original = "# 头\n甲\n乙\n\n# 候选\n# 丙\n";
        var editor = StaticTermFile.ToEditorText(original);
        var written = StaticTermFile.FromEditorText(editor, original);
        var editorAgain = StaticTermFile.ToEditorText(written);
        var writtenAgain = StaticTermFile.FromEditorText(editorAgain, written);

        Assert.AreEqual(editor, editorAgain);
        Assert.AreEqual(written, writtenAgain);
        CollectionAssert.AreEqual(new[] { "甲", "乙" }, StaticTermFile.Parse(written).ToArray());
    }
}
