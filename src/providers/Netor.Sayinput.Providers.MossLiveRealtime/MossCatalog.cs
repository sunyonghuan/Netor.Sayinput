using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// MOSS 动态目录拉取（07 定稿 §3 MOSS 节）：models 与 voices 两个 REST 接口，
/// 供 CLI 的 models / voices / voice-validate 命令复用。
/// 实测背景（2026-12-09，真实账号）：音色目录 1200+ 条仍 has_more=true，
/// 第 9 页起服务端返回 upstream_failed，故定稿裁定翻页上限 4 页 + choices 512 项截断。
/// 全部 BCL 实现（HttpClient + JsonDocument 手工解析），禁反射序列化；
/// 任何输出（message / choices）不得出现 apiKey，HTTP 失败只报状态码不报响应体。
/// </summary>
internal static class MossCatalog
{
    /// <summary>endpoint 未配置时使用的官方默认 realtime 端点。</summary>
    private const string DefaultEndpoint = "wss://api.mosi.cn/v1/realtime";

    /// <summary>推荐模型：实测 /v1/models 列表不含该稳定 ID，缺失时补首位。</summary>
    private const string RecommendedModel = "moss-live-1.0";

    /// <summary>视觉实时模型前缀：不支持纯语音实时对话，排末尾并标注。</summary>
    private const string VisionPrefix = "moss-vl-realtime-";

    /// <summary>voices 翻页上限（定稿裁定，实测背景见类注释）。</summary>
    private const int MaxVoicePages = 4;

    /// <summary>voices choices 上限，超出截断并在 message 说明。</summary>
    private const int MaxVoiceChoices = 512;

    /// <summary>响应体读取上限 256KiB，超限视为协议错（退 3）。</summary>
    private const int MaxBodyBytes = 256 * 1024;

    /// <summary>单次 HTTP 请求超时（07 定稿 §2.4：目录类接口 15s）。</summary>
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// 拉取模型列表：GET {httpBase}/v1/models（Bearer，15s，响应体上限 256KiB）。
    /// 解析 data[].id（去重、跳过空白）；推荐 moss-live-1.0 永远第一（列表没有也补），
    /// moss-vl-realtime- 前缀（OrdinalIgnoreCase）排末尾并标注「（不支持实时对话）」，
    /// 其余保持服务端顺序。空列表补推荐后仍非空，退 0。
    /// 失败分支：地址无法推导 / 401 / 403 / 其他非 2xx / 网络异常 → 退 4；
    /// JSON 损坏或缺 data 数组 → 退 3。
    /// </summary>
    public static async Task<CatalogResult> FetchModelsAsync(CliConfig config)
    {
        var httpBase = ResolveHttpBase(config);
        if (httpBase is null)
        {
            return new CatalogResult(4, "服务地址无法推导", null);
        }

        var fetch = await FetchJsonAsync(
            httpBase + "/v1/models", config.ApiKey, "连接模型列表接口失败").ConfigureAwait(false);
        if (fetch.ExitCode != 0)
        {
            return new CatalogResult(fetch.ExitCode, fetch.Message, null);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(fetch.Body ?? "");
        }
        catch (JsonException)
        {
            return new CatalogResult(3, "上游响应不符合协议", null);
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                return new CatalogResult(3, "上游响应不符合协议", null);
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var normal = new List<string>();
            var vision = new List<string>();
            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("id", out var idValue)
                    || idValue.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var id = idValue.GetString();
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                {
                    continue;
                }

                if (string.Equals(id, RecommendedModel, StringComparison.Ordinal))
                {
                    continue; // 推荐项固定首位，下面统一补入。
                }

                if (id.StartsWith(VisionPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    vision.Add(id);
                }
                else
                {
                    normal.Add(id);
                }
            }

            var choices = new List<(string Value, string Label)>(seen.Count + 1)
            {
                (RecommendedModel, RecommendedModel + "（推荐，实时对话）"),
            };
            foreach (var id in normal)
            {
                choices.Add((id, id));
            }

            foreach (var id in vision)
            {
                choices.Add((id, id + "（不支持实时对话）"));
            }

            return new CatalogResult(0, "已获取模型列表", choices.ToArray());
        }
    }

    /// <summary>
    /// 拉取音色目录：GET {httpBase}/v1/audio/voices?limit=150（Bearer，15s，响应体上限 256KiB）。
    /// has_more=true 且 next_cursor 非空时带 &amp;after={Uri.EscapeDataString(next_cursor)} 翻页，
    /// 上限 4 页（定稿裁定，实测背景见类注释）。解析 data[].id 与 data[].name
    /// （name 非空用 name 否则 id 作 label），按 id 去重；超 512 项截断并在 message 说明。
    /// 失败码分支与 <see cref="FetchModelsAsync"/> 相同。
    /// </summary>
    public static async Task<CatalogResult> FetchVoicesAsync(CliConfig config)
    {
        var httpBase = ResolveHttpBase(config);
        if (httpBase is null)
        {
            return new CatalogResult(4, "服务地址无法推导", null);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var choices = new List<(string Value, string Label)>();
        string? cursor = null;
        for (var page = 0; page < MaxVoicePages; page++)
        {
            var url = httpBase + "/v1/audio/voices?limit=150";
            if (!string.IsNullOrEmpty(cursor))
            {
                url += "&after=" + Uri.EscapeDataString(cursor);
            }

            var fetch = await FetchJsonAsync(
                url, config.ApiKey, "连接音色列表接口失败").ConfigureAwait(false);
            if (fetch.ExitCode != 0)
            {
                return new CatalogResult(fetch.ExitCode, fetch.Message, null);
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(fetch.Body ?? "");
            }
            catch (JsonException)
            {
                return new CatalogResult(3, "上游响应不符合协议", null);
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("data", out var data)
                    || data.ValueKind != JsonValueKind.Array)
                {
                    return new CatalogResult(3, "上游响应不符合协议", null);
                }

                foreach (var item in data.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !item.TryGetProperty("id", out var idValue)
                        || idValue.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var id = idValue.GetString();
                    if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                    {
                        continue;
                    }

                    var name = item.TryGetProperty("name", out var nameValue)
                        && nameValue.ValueKind == JsonValueKind.String
                            ? nameValue.GetString()
                            : null;
                    choices.Add((id, string.IsNullOrWhiteSpace(name) ? id : name));
                }

                var hasMore = root.TryGetProperty("has_more", out var moreValue)
                    && moreValue.ValueKind == JsonValueKind.True;
                cursor = root.TryGetProperty("next_cursor", out var cursorValue)
                    && cursorValue.ValueKind == JsonValueKind.String
                        ? cursorValue.GetString()
                        : null;
                if (!hasMore || string.IsNullOrEmpty(cursor))
                {
                    break;
                }
            }
        }

        if (choices.Count > MaxVoiceChoices)
        {
            choices.RemoveRange(MaxVoiceChoices, choices.Count - MaxVoiceChoices);
            return new CatalogResult(0, "音色超过 512 项已截断，请用校验命令确认手填 ID", choices.ToArray());
        }

        return new CatalogResult(0, "已获取音色列表", choices.ToArray());
    }

    /// <summary>
    /// 推导 HTTP 基址：endpoint 空白时用官方默认端点，再经 CliSupport.DeriveHttpBase
    /// （wss→https、ws→http，只留 scheme+host）；非法返回 null，由调用方退 4。
    /// </summary>
    private static string? ResolveHttpBase(CliConfig config) =>
        CliSupport.DeriveHttpBase(
            string.IsNullOrWhiteSpace(config.Endpoint) ? DefaultEndpoint : config.Endpoint);

    /// <summary>
    /// 发起一次 GET 并读取响应体（上限 256KiB）。
    /// 401/403 → 退 4「鉴权失败，请检查 API Key」（只报状态码不报响应体）；
    /// 其他非 2xx → 退 4「服务端返回 HTTP {code}」；
    /// HttpRequestException / OperationCanceledException（含超时）/ IOException →
    /// 退 4 <paramref name="failMessage"/>；响应体超限 → 退 3。
    /// 异常细节不落任何输出（脱敏约定），apiKey 只进请求头不进结果。
    /// </summary>
    private static async Task<HttpFetchResult> FetchJsonAsync(
        string url, string? apiKey, string failMessage)
    {
        try
        {
            using var client = new HttpClient { Timeout = HttpTimeout };
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new HttpFetchResult(4, "鉴权失败，请检查 API Key", null);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new HttpFetchResult(4, $"服务端返回 HTTP {(int)response.StatusCode}", null);
            }

            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            while (true)
            {
                var read = await stream.ReadAsync(chunk).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                if (buffer.Length + read > MaxBodyBytes)
                {
                    return new HttpFetchResult(3, "上游响应不符合协议", null);
                }

                buffer.Write(chunk, 0, read);
            }

            return new HttpFetchResult(0, string.Empty, Encoding.UTF8.GetString(buffer.ToArray()));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return new HttpFetchResult(4, failMessage, null);
        }
    }

    /// <summary>内部 HTTP 拉取结果：ExitCode 0 时 Body 为响应体文本，否则为 null。</summary>
    private sealed record HttpFetchResult(int ExitCode, string Message, string? Body);
}

/// <summary>
/// 目录拉取结果：ExitCode 0 成功 / 3 协议错（上游响应无法解析）/ 4 连接失败
/// （地址无法推导、鉴权失败、非 2xx、DNS/TCP/超时）；Choices 仅成功时非 null，
/// Value 为模型 / 音色 ID，Label 为展示文案。
/// </summary>
internal sealed record CatalogResult(
    int ExitCode, string Message, (string Value, string Label)[]? Choices);