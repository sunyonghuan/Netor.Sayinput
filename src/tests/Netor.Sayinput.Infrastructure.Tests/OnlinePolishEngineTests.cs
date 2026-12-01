using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Inference;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 线上整理的请求体、错误映射与可用性判定（04 线上整理方案 §6.2、§6.3）。
/// 用假 handler 拦请求，不联网。
/// </summary>
[TestClass]
public sealed class OnlinePolishEngineTests
{
    private const string BaseUrl = "https://api.example.com/v1";
    private static readonly Lazy<string> PromptDirectory = new(CreatePromptDirectory);

    [TestMethod]
    public void IsAvailable_FalseWhenBaseUrlOrKeyMissing()
    {
        Assert.IsFalse(CreateEngine(new PolishOptions { OnlineApiKey = "sk" }).IsAvailable);
        Assert.IsFalse(CreateEngine(new PolishOptions { OnlineBaseUrl = BaseUrl }).IsAvailable);
        Assert.IsFalse(CreateEngine(new PolishOptions { OnlineBaseUrl = "  ", OnlineApiKey = "  " }).IsAvailable);
        Assert.IsTrue(CreateEngine(new PolishOptions { OnlineBaseUrl = BaseUrl, OnlineApiKey = "sk" }).IsAvailable);
    }

    [TestMethod]
    public async Task PolishAsync_SendsOnlyModelAndMessages()
    {
        var handler = new RecordingHandler(_ => Ok("整理后的一行。"));
        var engine = CreateEngine(Online("gpt-4o-mini"), handler);

        var result = await engine.PolishAsync("这是一个足够长的口述句子，用来通过长度守卫。", PolishMode.Light, CancellationToken.None);

        Assert.AreEqual("整理后的一行。", result.Text);
        Assert.IsNull(result.Confidence);
        Assert.IsFalse(result.FellBackToOriginal);

        var request = handler.Single;
        Assert.AreEqual("https://api.example.com/v1/chat/completions", request.Uri.ToString());
        Assert.AreEqual("Bearer sk-test", request.Authorization);
        StringAssert.Contains(request.Body, "\"model\":\"gpt-4o-mini\"");
        StringAssert.Contains(request.Body, "\"messages\"");
        Assert.IsFalse(request.Body.Contains("temperature", StringComparison.Ordinal), "线上请求体不得带 temperature");
        Assert.IsFalse(request.Body.Contains("max_tokens", StringComparison.Ordinal), "线上请求体不得带 max_tokens");
        Assert.IsFalse(request.Body.Contains("logprobs", StringComparison.Ordinal), "线上请求体不得带 logprobs");
        Assert.IsFalse(request.Body.Contains("lora", StringComparison.Ordinal), "线上请求体不得带 lora");
    }

    [TestMethod]
    public async Task PolishAsync_ShortInput_SkipsRequest()
    {
        var handler = new RecordingHandler(_ => Ok("不该被调用"));
        var engine = CreateEngine(Online("gpt-4o-mini"), handler);

        var result = await engine.PolishAsync("嗯", PolishMode.Light, CancellationToken.None);

        Assert.AreEqual("嗯", result.Text);
        Assert.AreEqual(0, handler.Count);
    }

    [TestMethod]
    public async Task PolishAsync_EmptyModelContent_FallsBackToOriginal()
    {
        var handler = new RecordingHandler(_ => Ok("   "));
        var engine = CreateEngine(Online("gpt-4o-mini"), handler);

        const string original = "原句保留，模型返回空白。";
        var result = await engine.PolishAsync(original, PolishMode.Light, CancellationToken.None);

        Assert.AreEqual(original, result.Text);
        Assert.IsTrue(result.FellBackToOriginal);
    }

    [TestMethod]
    public async Task PolishAsync_Unauthorized_ReportsKeyProblem()
    {
        var engine = CreateEngine(Online("gpt-4o-mini"), new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        var error = await Assert.ThrowsExactlyAsync<AsrInferenceException>(
            () => engine.PolishAsync("这是一个足够长的句子，用来触发真实请求。", PolishMode.Light, CancellationToken.None));
        StringAssert.Contains(error.Message, "API Key");
    }

    [TestMethod]
    public async Task PolishAsync_NotFound_MentionsBaseUrl()
    {
        var engine = CreateEngine(Online("gpt-4o-mini"), new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

        var error = await Assert.ThrowsExactlyAsync<AsrInferenceException>(
            () => engine.PolishAsync("这是一个足够长的句子，用来触发真实请求。", PolishMode.Light, CancellationToken.None));
        StringAssert.Contains(error.Message, "Base URL");
    }

    [TestMethod]
    public async Task PolishAsync_ServerError_ReportsStatusCode()
    {
        var engine = CreateEngine(Online("gpt-4o-mini"), new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)));

        var error = await Assert.ThrowsExactlyAsync<AsrInferenceException>(
            () => engine.PolishAsync("这是一个足够长的句子，用来触发真实请求。", PolishMode.Light, CancellationToken.None));
        StringAssert.Contains(error.Message, "502");
    }

    [TestMethod]
    public async Task Transport_Timeout_ReportsTimeout()
    {
        // 配置层超时下限是 10 秒（OnlineEndpoint.TimeoutOf），那会让本测试跑满 10 秒；
        // 这里直接向传输层传一个短超时，验证的是同一段超时映射代码。
        var handler = new RecordingHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            return Ok("不应到这里");
        });
        await using var transport = new HttpChatTransport(handler, NullLogger.Instance);

        var error = await Assert.ThrowsExactlyAsync<AsrInferenceException>(() => transport.SendAsync(
            new Uri("https://api.example.com/v1/chat/completions"),
            Encoding.UTF8.GetBytes("{}"),
            "sk-test",
            TimeSpan.FromMilliseconds(200),
            CancellationToken.None));
        StringAssert.Contains(error.Message, "超时");
    }

    [TestMethod]
    public async Task Transport_CallerCancellation_IsNotReportedAsTimeout()
    {
        var handler = new RecordingHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            return Ok("不应到这里");
        });
        await using var transport = new HttpChatTransport(handler, NullLogger.Instance);
        using var cancel = new CancellationTokenSource();
        cancel.CancelAfter(100);

        // 取消来自调用方时必须原样抛出，不能被误当成超时。
        // Task.Delay 抛的是 TaskCanceledException（OperationCanceledException 子类），不是精确类型，所以手写断言。
        try
        {
            await transport.SendAsync(
                new Uri("https://api.example.com/v1/chat/completions"),
                Encoding.UTF8.GetBytes("{}"),
                "sk-test",
                TimeSpan.FromSeconds(30),
                cancel.Token).ConfigureAwait(false);
            Assert.Fail("调用方取消时应抛出取消异常。");
        }
        catch (OperationCanceledException)
        {
            // 预期：原样冒泡，保留调用方取消语义。
        }
        catch (AsrInferenceException)
        {
            Assert.Fail("调用方取消不得被包装成推理失败。");
        }
    }

    [TestMethod]
    public async Task ExtractAsync_IgnoresMaxTokens()
    {
        var handler = new RecordingHandler(_ => Ok("关键词"));
        var engine = CreateEngine(Online("gpt-4o-mini"), handler);

        var text = await engine.ExtractAsync("屏幕上的一段文字", "提取术语", 128, CancellationToken.None);

        Assert.AreEqual("关键词", text);
        Assert.IsFalse(handler.Single.Body.Contains("max_tokens", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ExtractAsync_NotConfigured_ReturnsEmpty()
    {
        var engine = CreateEngine(new PolishOptions());
        var text = await engine.ExtractAsync("任意文字", "提示词", 128, CancellationToken.None);
        Assert.AreEqual(string.Empty, text);
    }

    [TestMethod]
    public async Task ReminderChatAsync_WritesEveryMessage()
    {
        var handler = new RecordingHandler(_ => Ok("{\"action\":\"none\"}"));
        var engine = CreateEngine(Online("gpt-4o-mini"), handler);

        var reply = await engine.ReminderChatAsync(
            [new ChatMessage("system", "你是提醒助手"), new ChatMessage("user", "十分钟后提醒我")],
            CancellationToken.None);

        Assert.AreEqual("{\"action\":\"none\"}", reply);

        // Utf8JsonWriter 会把非 ASCII 转义成 \\uXXXX，不能直接搜中文原文，要解析 JSON。
        using var document = JsonDocument.Parse(handler.Single.Body);
        var messages = document.RootElement.GetProperty("messages");
        Assert.AreEqual(2, messages.GetArrayLength());
        Assert.AreEqual("system", messages[0].GetProperty("role").GetString());
        Assert.AreEqual("你是提醒助手", messages[0].GetProperty("content").GetString());
        Assert.AreEqual("user", messages[1].GetProperty("role").GetString());
        Assert.AreEqual("十分钟后提醒我", messages[1].GetProperty("content").GetString());
        Assert.IsFalse(document.RootElement.TryGetProperty("max_tokens", out _));
    }

    [TestMethod]
    public async Task PolishAsync_InvalidBaseUrl_ThrowsBeforeRequest()
    {
        var handler = new RecordingHandler(_ => Ok("不该被调用"));
        var engine = CreateEngine(Online("gpt-4o-mini") with { OnlineBaseUrl = "api.example.com" }, handler);

        await Assert.ThrowsExactlyAsync<AsrInferenceException>(
            () => engine.PolishAsync("这是一个足够长的句子，用来触发真实请求。", PolishMode.Light, CancellationToken.None));
        Assert.AreEqual(0, handler.Count);
    }

    private static PolishOptions Online(string model) => new()
    {
        Engine = PolishEngineKind.Online,
        OnlineBaseUrl = BaseUrl,
        OnlineApiKey = "sk-test",
        OnlineModel = model,

        // 绝对路径：OnlineEndpoint 之外的提示词目录直接用这个，不再拼 models 前缀。
        LoraDir = PromptDirectory.Value,
    };

    private static OnlinePolishEngine CreateEngine(PolishOptions polish, HttpMessageHandler? handler = null)
    {
        var settings = new MemorySettings(new AppOptions { Polish = polish });
        var paths = new PathResolver(Path.GetTempPath(), Path.GetTempPath());
        var transport = new HttpChatTransport(handler ?? new RecordingHandler(_ => Ok(string.Empty)), NullLogger.Instance);
        return new OnlinePolishEngine(settings, transport, paths, NullLogger.Instance);
    }

    /// <summary>线上整理同样要读人格 system 提示词，测试准备一份最小可用的提示词目录。</summary>
    private static string CreatePromptDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sayinput-online-prompts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        foreach (var name in new[]
        {
            "basic_prompt.txt",
            "deep_prompt.txt",
            "mail_prompt.txt",
            "genz_prompt.txt",
            "tech_prompt.txt",
            "spec_prompt.txt",
            "review_prompt.txt",
        })
        {
            File.WriteAllText(Path.Combine(directory, name), "把口语整理成书面语。");
        }

        return directory;
    }

    private static HttpResponseMessage Ok(string content)
    {
        var json = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":"
            + JsonSerializer.Serialize(content)
            + "}}]}";
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
    }

    private sealed record Captured(Uri Uri, string Body, string? Authorization);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;
        private readonly List<Captured> _captured = [];

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
            : this((request, _) => Task.FromResult(respond(request)))
        {
        }

        public RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            _respond = respond;
        }

        public int Count => _captured.Count;

        public Captured Single => _captured.Count == 1
            ? _captured[0]
            : throw new AssertFailedException($"期望恰好 1 次请求，实际 {_captured.Count} 次。");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            _captured.Add(new Captured(request.RequestUri!, body, request.Headers.Authorization?.ToString()));
            return await _respond(request, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class MemorySettings(AppOptions current) : IAppSettings
    {
        public AppOptions Current { get; private set; } = current;

        public Task SaveAsync(AppOptions options, CancellationToken ct)
        {
            Current = options;
            return Task.CompletedTask;
        }

        public AppOptions Reload() => Current;

        public event EventHandler<AppOptions>? Changed { add { } remove { } }
    }
}
