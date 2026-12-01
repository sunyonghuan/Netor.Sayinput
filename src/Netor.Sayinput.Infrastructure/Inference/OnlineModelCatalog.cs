using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>
/// 设置页「拉取模型」按钮的实现：向 OpenAI 兼容 <c>GET /models</c> 要一次模型名列表（04 §6.5）。
/// <para>
/// 与 <see cref="OnlinePolishEngine"/> 分开：拉列表只发生在设置页，失败不该影响整理引擎，
/// 也不需要读提示词目录或本地模型。传输层复用同一个 <see cref="HttpChatTransport"/> 单例。
/// </para>
/// </summary>
internal sealed class OnlineModelCatalog : IOnlineModelCatalog
{
    private readonly HttpChatTransport _transport;
    private readonly ILogger _logger;

    public OnlineModelCatalog(HttpChatTransport transport, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(logger);
        _transport = transport;
        _logger = logger;
    }

    public async Task<IReadOnlyList<string>> ListAsync(
        string baseUrl,
        string apiKey,
        int timeoutSeconds,
        CancellationToken ct)
    {
        if (!OnlineEndpoint.TryCreateModels(baseUrl, out var endpoint))
        {
            throw new AsrInferenceException("Base URL 无效，需要完整的 http 或 https 地址。");
        }

        var timeout = OnlineEndpoint.TimeoutOf(timeoutSeconds);
        _logger.LogDebug("拉取线上模型列表：{Endpoint}", endpoint.GetLeftPart(UriPartial.Path));
        var body = await _transport.GetAsync(endpoint, apiKey, timeout, ct).ConfigureAwait(false);
        var models = OnlineModelList.Parse(body);
        if (models.Count == 0)
        {
            // 空列表本身不是异常，但要让用户看到「接口通了、模型名没解析到」与「接口失败」的区别。
            _logger.LogWarning("线上模型列表为空或格式不符：{Endpoint}", endpoint.GetLeftPart(UriPartial.Path));
        }

        return models;
    }
}
