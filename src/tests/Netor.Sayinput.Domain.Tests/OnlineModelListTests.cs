using System.Text;
using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>
/// 模型列表端点规范化与 <c>GET /models</c> 响应解析（04 线上整理方案 §6.5）。
/// 纯规则，不联网。
/// </summary>
[TestClass]
public sealed class OnlineModelListTests
{
    [TestMethod]
    public void ModelsEndpoint_BareHost_GetsV1Models()
    {
        Assert.IsTrue(OnlineEndpoint.TryCreateModels("https://api.openai.com", out var endpoint));
        Assert.AreEqual("https://api.openai.com/v1/models", endpoint.ToString());
    }

    [TestMethod]
    public void ModelsEndpoint_VersionedBase_AppendsOnlyModels()
    {
        Assert.IsTrue(OnlineEndpoint.TryCreateModels("https://api.deepseek.com/v1", out var endpoint));
        Assert.AreEqual("https://api.deepseek.com/v1/models", endpoint.ToString());
    }

    [TestMethod]
    public void ModelsEndpoint_ChatCompletionsUrl_IsRewrittenToModels()
    {
        // 用户可能把完整的整理端点粘进 Base URL，这时不应该拼成 /chat/completions/v1/models。
        Assert.IsTrue(OnlineEndpoint.TryCreateModels("https://api.openai.com/v1/chat/completions", out var endpoint));
        Assert.AreEqual("https://api.openai.com/v1/models", endpoint.ToString());
    }

    [TestMethod]
    public void ModelsEndpoint_AlreadyModels_IsKeptAsIs()
    {
        Assert.IsTrue(OnlineEndpoint.TryCreateModels("https://api.openai.com/v1/models", out var endpoint));
        Assert.AreEqual("https://api.openai.com/v1/models", endpoint.ToString());
    }

    [TestMethod]
    public void ModelsEndpoint_KeepsSameValidationAsChatEndpoint()
    {
        Assert.IsFalse(OnlineEndpoint.TryCreateModels("api.openai.com", out _));
        Assert.IsFalse(OnlineEndpoint.TryCreateModels("ftp://api.openai.com", out _));
        Assert.IsFalse(OnlineEndpoint.TryCreateModels("https://api.openai.com/v1?x=1", out _));
        Assert.IsFalse(OnlineEndpoint.TryCreateModels("https://api.openai.com/v1#top", out _));
        Assert.IsFalse(OnlineEndpoint.TryCreateModels(null, out _));
        Assert.IsFalse(OnlineEndpoint.TryCreateModels("   ", out _));
    }

    [TestMethod]
    public void Parse_ReadsDataIds_SortsAndDeduplicates()
    {
        var models = OnlineModelList.Parse(Utf8(
            """
            {"object":"list","data":[
              {"id":"gpt-4o-mini","object":"model"},
              {"id":"  gpt-4o  ","object":"model"},
              {"id":"gpt-4o-mini","object":"model"},
              {"object":"model"}
            ]}
            """));

        CollectionAssert.AreEqual(new[] { "gpt-4o", "gpt-4o-mini" }, models.ToArray());
    }

    [TestMethod]
    public void Parse_UnsupportedShape_ReturnsEmpty()
    {
        Assert.AreEqual(0, OnlineModelList.Parse(Utf8("""{"data":"nope"}""")).Count);
        Assert.AreEqual(0, OnlineModelList.Parse(Utf8("""{"models":[]}""")).Count);
        Assert.AreEqual(0, OnlineModelList.Parse(Utf8("[1,2,3]")).Count);
        Assert.AreEqual(0, OnlineModelList.Parse([]).Count);
    }

    [TestMethod]
    public void Parse_MalformedJson_ReturnsEmptyInsteadOfThrowing()
    {
        // 服务商返回 HTML 错误页时不能把解析异常抛给设置页。
        Assert.AreEqual(0, OnlineModelList.Parse(Utf8("<html>502</html>")).Count);
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
