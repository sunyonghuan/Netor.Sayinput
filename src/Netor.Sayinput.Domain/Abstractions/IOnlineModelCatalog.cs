namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 拉取线上整理服务可用的模型名（OpenAI 兼容 <c>GET /models</c>），供设置页下拉选择。
/// 结果是纯文本模型标识，不加载任何模型、不影响推理注册。
/// </summary>
public interface IOnlineModelCatalog
{
    /// <summary>
    /// 用给定的 Base URL 与 Key 拉一次模型列表。地址不合法、Key 无效、超时或返回格式不对时
    /// 抛 <see cref="Models.AsrInferenceException"/>，消息可直接展示给用户。
    /// 服务端返回空列表时返回空集合，不视为错误。
    /// </summary>
    /// <param name="baseUrl">用户填的 Base URL，允许不带 <c>/v1</c>，也允许直接给整理端点。</param>
    /// <param name="apiKey">Bearer Key。</param>
    /// <param name="timeoutSeconds">本次请求的超时秒数。</param>
    /// <param name="ct">取消令牌。</param>
    Task<IReadOnlyList<string>> ListAsync(string baseUrl, string apiKey, int timeoutSeconds, CancellationToken ct);
}
