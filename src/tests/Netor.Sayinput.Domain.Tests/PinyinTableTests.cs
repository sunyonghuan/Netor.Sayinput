using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 内置读音表契约测试，对应 04 §2.2.1 WAKE-C7 与 01-唤醒词关键词生成规范 §7 KW-AC-8 / KW-AC-9。
/// </summary>
[TestClass]
public sealed class PinyinTableTests
{
    [TestMethod]
    public void EmbeddedResource_IsPresent()
    {
        var assembly = typeof(PinyinTable).Assembly;

        Assert.IsTrue(
            assembly.GetManifestResourceNames().Any(n => n == PinyinTable.ResourceName),
            $"未找到嵌入资源 {PinyinTable.ResourceName}，实际包含：{string.Join(", ", assembly.GetManifestResourceNames())}");
    }

    [TestMethod]
    public void Table_LoadsWithoutError()
    {
        // 触发加载
        var available = PinyinTable.IsAvailable;

        Assert.IsTrue(available, $"读音表未能加载：{PinyinTable.LoadError}");
        Assert.IsNull(PinyinTable.LoadError);
    }

    [TestMethod]
    [DataRow('小', "x", "iǎo")]
    [DataRow('月', "y", "uè")]
    [DataRow('你', "n", "ǐ")]
    [DataRow('好', "h", "ǎo")]
    [DataRow('美', "m", "ěi")]
    [DataRow('略', "l", "üè")]
    public void TryGetSyllable_ReturnsExpectedReading(char ch, string expectedInitial, string expectedFinal)
    {
        var found = PinyinTable.TryGetSyllable(ch, out var initial, out var final);

        Assert.IsTrue(found, $"「{ch}」应有读音");
        Assert.AreEqual(expectedInitial, initial);
        Assert.AreEqual(expectedFinal, final);
    }

    [TestMethod]
    [DataRow('安', "ān")]
    [DataRow('儿', "ér")]
    [DataRow('嗯', "ń")]
    public void TryGetSyllable_ZeroInitial_ReturnsEmptyInitial(char ch, string expectedFinal)
    {
        var found = PinyinTable.TryGetSyllable(ch, out var initial, out var final);

        Assert.IsTrue(found, $"「{ch}」应有读音");
        Assert.AreEqual(string.Empty, initial, "零声母不得输出声母 token");
        Assert.AreEqual(expectedFinal, final);
    }

    [TestMethod]
    [DataRow('\u4DFF')]      // 覆盖区之前
    [DataRow('\uA000')]       // 覆盖区之后
    [DataRow('A')]            // 非汉字
    [DataRow('1')]
    public void TryGetSyllable_OutOfRange_ReturnsFalse(char ch)
    {
        var found = PinyinTable.TryGetSyllable(ch, out var initial, out var final);

        Assert.IsFalse(found);
        Assert.AreEqual(string.Empty, initial);
        Assert.AreEqual(string.Empty, final);
    }

    [TestMethod]
    public void TryGetSyllable_RareCharWithoutReading_ReturnsFalse_DoesNotThrow()
    {
        // 「兙」属 URO 区但 pypinyin 无读音，生成脚本标记为 0xFFFF
        var found = PinyinTable.TryGetSyllable('兙', out _, out _);

        Assert.IsFalse(found);
    }

    [TestMethod]
    public void TryGetPhonemes_XiaoYue_MatchesVerifiedKeywordLine()
    {
        var tokens = new List<string>();

        var ok = PinyinTable.TryGetPhonemes("小月", tokens);

        Assert.IsTrue(ok);
        Assert.AreEqual("x iǎo y uè", string.Join(' ', tokens), "KW-AC-1 的读音部分必须逐字节一致");
    }

    [TestMethod]
    public void TryGetPhonemes_NiHaoXiaoYue_MatchesVerifiedKeywordLine()
    {
        var tokens = new List<string>();

        var ok = PinyinTable.TryGetPhonemes("你好小月", tokens);

        Assert.IsTrue(ok);
        Assert.AreEqual("n ǐ h ǎo x iǎo y uè", string.Join(' ', tokens));
    }

    [TestMethod]
    public void TryGetPhonemes_PartiallyInvalidWord_ProducesNoPartialOutput()
    {
        var tokens = new List<string> { "sentinel" };

        var ok = PinyinTable.TryGetPhonemes("小兙", tokens);

        Assert.IsFalse(ok, "含无读音字的词必须整词失败");
        CollectionAssert.AreEqual(new[] { "sentinel" }, tokens, "失败时不得残留部分音素");
    }

    [TestMethod]
    public void TryGetPhonemes_EmptyWord_ReturnsFalse()
    {
        var tokens = new List<string>();

        Assert.IsFalse(PinyinTable.TryGetPhonemes(ReadOnlySpan<char>.Empty, tokens));
        Assert.AreEqual(0, tokens.Count);
    }
}