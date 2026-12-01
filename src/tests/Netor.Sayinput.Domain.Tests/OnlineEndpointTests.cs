using Netor.Sayinput.Domain.Logic;

namespace Netor.Sayinput.Domain.Tests;

/// <summary>线上整理 Base URL 规范化与超时钳制的纯规则（04 线上整理方案 §6.3）。</summary>
[TestClass]
public sealed class OnlineEndpointTests
{
    [TestMethod]
    public void BareHost_GetsV1ChatCompletions()
    {
        Assert.IsTrue(OnlineEndpoint.TryCreate("https://api.openai.com", out var endpoint));
        Assert.AreEqual("https://api.openai.com/v1/chat/completions", endpoint.ToString());
    }

    [TestMethod]
    public void TrailingSlash_DoesNotProduceDoubleSlash()
    {
        Assert.IsTrue(OnlineEndpoint.TryCreate("https://api.openai.com/", out var endpoint));
        Assert.AreEqual("https://api.openai.com/v1/chat/completions", endpoint.ToString());
    }

    [TestMethod]
    public void VersionedBase_AppendsOnlyChatCompletions()
    {
        Assert.IsTrue(OnlineEndpoint.TryCreate("https://api.openai.com/v1", out var endpoint));
        Assert.AreEqual("https://api.openai.com/v1/chat/completions", endpoint.ToString());
    }

    [TestMethod]
    public void FullEndpoint_IsKeptAsIs()
    {
        Assert.IsTrue(OnlineEndpoint.TryCreate("https://api.deepseek.com/v1/chat/completions", out var endpoint));
        Assert.AreEqual("https://api.deepseek.com/v1/chat/completions", endpoint.ToString());
    }

    [TestMethod]
    public void DeepSeekStyleBase_AppendsV1()
    {
        Assert.IsTrue(OnlineEndpoint.TryCreate("https://api.deepseek.com", out var endpoint));
        Assert.AreEqual("https://api.deepseek.com/v1/chat/completions", endpoint.ToString());
    }

    [TestMethod]
    public void LeadingAndTrailingSpaces_AreTrimmed()
    {
        Assert.IsTrue(OnlineEndpoint.TryCreate("  https://api.openai.com/v1  ", out var endpoint));
        Assert.AreEqual("https://api.openai.com/v1/chat/completions", endpoint.ToString());
    }

    [TestMethod]
    public void QueryAndFragment_AreRejected()
    {
        Assert.IsFalse(OnlineEndpoint.TryCreate("https://api.openai.com/v1?x=1", out _));
        Assert.IsFalse(OnlineEndpoint.TryCreate("https://api.openai.com/v1#top", out _));
    }

    [TestMethod]
    public void NonHttpScheme_IsRejected()
    {
        Assert.IsFalse(OnlineEndpoint.TryCreate("ftp://api.openai.com", out _));
        Assert.IsFalse(OnlineEndpoint.TryCreate("api.openai.com/v1", out _));
    }

    [TestMethod]
    public void EmptyOrNull_IsRejected()
    {
        Assert.IsFalse(OnlineEndpoint.TryCreate(null, out _));
        Assert.IsFalse(OnlineEndpoint.TryCreate("", out _));
        Assert.IsFalse(OnlineEndpoint.TryCreate("   ", out _));
    }

    [TestMethod]
    public void Timeout_IsClampedToConfiguredRange()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(10), OnlineEndpoint.TimeoutOf(1));
        Assert.AreEqual(TimeSpan.FromSeconds(600), OnlineEndpoint.TimeoutOf(100_000));
        Assert.AreEqual(TimeSpan.FromSeconds(45), OnlineEndpoint.TimeoutOf(45));
    }

    [TestMethod]
    public void Timeout_NonPositive_FallsBackToDefault()
    {
        Assert.AreEqual(TimeSpan.FromSeconds(OnlineEndpoint.DefaultTimeoutSeconds), OnlineEndpoint.TimeoutOf(0));
        Assert.AreEqual(TimeSpan.FromSeconds(OnlineEndpoint.DefaultTimeoutSeconds), OnlineEndpoint.TimeoutOf(-5));
    }
}
