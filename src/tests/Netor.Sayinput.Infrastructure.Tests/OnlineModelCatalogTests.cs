using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Inference;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 设置页「拉取模型」：请求地址、鉴权、失败映射与空列表语义（04 线上整理方案 §6.5）。
/// 用假 handler 拦请求，不联网。
/// </summary>
[TestClass]
public sealed class OnlineModelCatalogTests
{
    [TestMethod]
    public async Task ListAsync_RequestsModelsEndpointWithBearer()
    {
        var handler = new RecordingHandler(_ => Json(ModelsJson("gpt-4o", "gpt-4o-mini")));
        var catalog = CreateCatalog(handler);

        var models = await catalog.ListAsync("https://api.example.com/v1", "sk-test", 30, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "gpt-4o", "gpt-4o-mini" }, models.ToArray());
        var request = handler.Single;
        Assert.AreEqual("https://api.example.com/v1/models", request.Uri.ToString());
        Assert.AreEqual("Bearer sk-test", request.Authorization);
        Assert.AreEqual(HttpMethod.Get, request.Method);
        Assert.AreEqual(string.Empty, request.Body, "拉模型列表是 GET，不应带请求体");
    }

    [TestMethod]
    public async Task ListAsync_BaseUrlWithoutV1_StillHitsModels()
    {
        var handler = new RecordingHandler(_ => Json(ModelsJson("deepseek-chat")));
        var catalog = CreateCatalog(handler);

        var models = await catalog.ListAsync("https://api.deepseek.com", "sk-test", 30, CancellationToken.None);

        Assert.AreEqual(1, models.Count);
        Assert.AreEqual("https://api.deepseek.com/v1/models", handler.Single.Uri.ToString());
    }

    [TestMethod]
    public async Task ListAsync_InvalidBaseUrl_ThrowsWithoutRequest()
    {
        var handler = new RecordingHandler(_ => Json(ModelsJson("gpt-4o")));
        var catalog = CreateCatalog(handler);

        var error = await Assert.ThrowsExactlyAsync<AsrInferenceException>(
            () => catalog.ListAsync("api.example.com", "sk-test", 30, CancellationToken.None));
        StringAssert.Contains(error.Message, "Base URL");
        Assert.AreEqual(0, handler.Count);
    }

    [TestMethod]
    public async Task ListAsync_Unauthorized_ReportsKeyProblem()
    {
        var catalog = CreateCatalog(new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        var error = await Assert.ThrowsExactlyAsync<AsrInferenceException>(
            () => catalog.ListAsync("https://api.example.com/v1", "sk-test", 30, CancellationToken.None));
        StringAssert.Contains(error.Message, "API Key");
        Assert.IsFalse(error.Message.Contains("sk-test", StringComparison.Ordinal), "错误信息不得包含 Key 本身");
    }

    [TestMethod]
    public async Task ListAsync_NotFound_MentionsBaseUrl()
    {
        var catalog = CreateCatalog(new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

        var error = await Assert.ThrowsExactlyAsync<AsrInferenceException>(
            () => catalog.ListAsync("https://api.example.com/v1", "sk-test", 30, CancellationToken.None));
        StringAssert.Contains(error.Message, "Base URL");
    }

    [TestMethod]
    public async Task ListAsync_EmptyBody_ReturnsEmptyListInsteadOfThrowing()
    {
        // 服务商没有 /models：接口通了但没有名字，调用方要能把「空列表」和「请求失败」分开提示。
        var catalog = CreateCatalog(new RecordingHandler(_ => Json("{}")));

        var models = await catalog.ListAsync("https://api.example.com/v1", "sk-test", 30, CancellationToken.None);

        Assert.AreEqual(0, models.Count);
    }

    [TestMethod]
    public async Task ListAsync_CallerCancellation_IsNotReportedAsFailure()
    {
        var handler = new RecordingHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
            return Json(ModelsJson("gpt-4o"));
        });
        var catalog = CreateCatalog(handler);
        using var cancel = new CancellationTokenSource();
        cancel.CancelAfter(100);

        try
        {
            await catalog.ListAsync("https://api.example.com/v1", "sk-test", 30, cancel.Token).ConfigureAwait(false);
            Assert.Fail("调用方取消时应抛出取消异常。");
        }
        catch (OperationCanceledException)
        {
            // 预期：取消原样冒泡。
        }
        catch (AsrInferenceException)
        {
            Assert.Fail("调用方取消不得被包装成推理失败。");
        }
    }

    private static OnlineModelCatalog CreateCatalog(HttpMessageHandler handler)
    {
        var transport = new HttpChatTransport(handler, NullLogger.Instance);
        return new OnlineModelCatalog(transport, NullLogger.Instance);
    }

    private static string ModelsJson(params string[] ids) =>
        "{\"object\":\"list\",\"data\":["
        + string.Join(",", ids.Select(static id => "{\"id\":\"" + id + "\",\"object\":\"model\"}"))
        + "]}";

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private sealed record Captured(Uri Uri, string Body, string? Authorization, HttpMethod Method);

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
            _captured.Add(new Captured(
                request.RequestUri!,
                body,
                request.Headers.Authorization?.ToString(),
                request.Method));
            return await _respond(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
