using System.Text.Json;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// <c>data.choices</c> 的解析（05 §5.5、§6.3）。不启动子进程：直接喂 JSON 给解析器，
/// 因为这里要覆盖的是「子进程写了各种奇怪形状时主程序怎么办」。
/// </summary>
[TestClass]
public sealed class ProviderChoicesParsingTests
{
    private static IReadOnlyList<ProviderEnumOption> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return ProviderCliRunner.ParseChoices(document.RootElement);
    }

    [TestMethod]
    public void 标准形态按声明顺序解析()
    {
        var options = Parse("""
            [
              { "value": "moss-live-1.0", "label": "moss-live-1.0" },
              { "value": "moss-live-1.0-2026-11-02", "label": "最新版" }
            ]
            """);

        Assert.AreEqual(2, options.Count);
        Assert.AreEqual("moss-live-1.0", options[0].Value);
        Assert.AreEqual("moss-live-1.0", options[0].Label);
        Assert.AreEqual("moss-live-1.0-2026-11-02", options[1].Value);
        Assert.AreEqual("最新版", options[1].Label);
    }

    [TestMethod]
    public void 缺少label时用value补()
    {
        var options = Parse("""[{ "value": "m1" }, { "value": "m2", "label": "" }]""");

        Assert.AreEqual(2, options.Count);
        Assert.AreEqual("m1", options[0].Label);
        Assert.AreEqual("m2", options[1].Label, "空 label 也应回落到 value");
    }

    [TestMethod]
    public void 空value与重复value被跳过()
    {
        var options = Parse("""
            [
              { "value": "" },
              { "value": "   " },
              { "value": "m1", "label": "第一" },
              { "value": "m1", "label": "重复" },
              { "label": "没有 value" },
              42,
              null
            ]
            """);

        Assert.AreEqual(1, options.Count);
        Assert.AreEqual("m1", options[0].Value);
        Assert.AreEqual("第一", options[0].Label, "重复项应保留首次出现的 label");
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("\"not-an-array\"")]
    [DataRow("42")]
    [DataRow("null")]
    public void 非数组形态返回空集而不抛(string json)
    {
        Assert.AreEqual(0, Parse(json).Count);
    }

    [TestMethod]
    public void 空数组返回空集()
    {
        Assert.AreEqual(0, Parse("[]").Count);
    }

    [TestMethod]
    public void value不是字符串的项被跳过()
    {
        var options = Parse("""[{ "value": 1 }, { "value": true }, { "value": "ok" }]""");

        Assert.AreEqual(1, options.Count);
        Assert.AreEqual("ok", options[0].Value);
    }
}
