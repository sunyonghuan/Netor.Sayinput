using System.Text.Json;
using System.Text.Json.Serialization;

namespace Netor.Sayinput.Providers.Mosslive;

/// <summary>
/// CLI 命令 <c>models</c>：用当前配置的地址与密钥取回可用模型列表，供设置页「模型 ID」下拉填充（05 §5.5、§6.3）。
/// 只做一次 <c>GET /v1/models</c>，不建 WebSocket 会话、不产生转写计费。
/// </summary>
internal static class ModelsCommand
{
    private const int ExitOk = 0;
    private const int ExitConfigInvalid = 1;
    private const int ExitArgument = 2;
    private const int ExitNetwork = 4;
    private const int MaxBytes = 256 * 1024;

    public static async Task<int> RunAsync(string[] args)
    {
        var configPath = Program.ReadConfigPath(args);
        if (string.IsNullOrWhiteSpace(configPath))
        {
            WriteResult(ok: false, message: "缺少 --config 参数", data: null);
            return ExitArgument;
        }

        // 模型列表是「改正错误模型」的入口：不能用会因模型不兼容而拒绝的校验。
        var (config, error) = MossConfig.Load(configPath, validateModel: false);
        if (config is null)
        {
            WriteResult(ok: false, message: error ?? "配置不可用", data: null);
            return ExitConfigInvalid;
        }

        // 模型列表挂在 HTTP 根上，与会话地址不同协议：wss → https，ws → http，去掉查询串。
        if (!TryBuildModelsUri(config.Endpoint, out var modelsUri))
        {
            WriteResult(ok: false, message: "服务地址无法推导出模型列表地址", data: null);
            return ExitConfigInvalid;
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            using var request = new HttpRequestMessage(HttpMethod.Get, modelsUri);
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + config.ApiKey);

            using var response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                // 状态码而非响应体：401/403 的响应体可能回显密钥片段。
                var failure = (int)response.StatusCode switch
                {
                    401 or 403 => "鉴权失败，请检查 API Key",
                    _ => "服务端返回 HTTP " + (int)response.StatusCode,
                };

                WriteResult(ok: false, message: failure, data: null);
                return (int)response.StatusCode is 401 or 403 ? ExitConfigInvalid : ExitNetwork;
            }

            var body = await ReadLimitedAsync(response).ConfigureAwait(false);
            var ids = ParseModelIds(body);

            if (ids.Count == 0)
            {
                WriteResult(ok: false, message: "接口没有返回任何模型", data: null);
                return ExitConfigInvalid;
            }

            // 列表里混着识别、TTS、图像等模型，直接全给下拉等于让用户踩坑：
            // 选了已知不兼容的实时视觉模型，服务端只回 close 1002 invalid control event。
            // 但也不能只留白名单：moss-live-1.0 是文档给出的实时对话 ID，却不在这个列表里。
            // 做法是：推荐模型补到首位（列表里没有也补），已知不兼容的排到末尾并标注。
            var choices = RealtimeModels.BuildChoices(ids);
            var hidden = ids.Count(RealtimeModels.IsKnownUnsupported);

            var summary = hidden > 0
                ? $"已取回 {choices.Length} 个模型，其中 {hidden} 个不支持实时转写（已标注）"
                : $"已取回 {choices.Length} 个模型";

            WriteResult(ok: true, message: summary, data: new ModelsCommandData { Choices = choices });
            return ExitOk;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            WriteResult(ok: false, message: "连接模型列表接口失败", data: null);
            return ExitNetwork;
        }
    }

    /// <summary>
    /// 会话地址 → 模型列表地址：<c>wss://host/v1/realtime</c> 变成 <c>https://host/v1/models</c>。
    /// 认不出 <c>/v1</c> 时退回 <c>scheme://host/v1/models</c>。
    /// </summary>
    internal static bool TryBuildModelsUri(string endpoint, out Uri modelsUri)
    {
        modelsUri = null!;

        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        var scheme = uri.Scheme switch
        {
            "wss" => Uri.UriSchemeHttps,
            "ws" => Uri.UriSchemeHttp,
            "https" => Uri.UriSchemeHttps,
            "http" => Uri.UriSchemeHttp,
            _ => null,
        };

        if (scheme is null)
        {
            return false;
        }

        var path = uri.AbsolutePath;
        var marker = path.IndexOf("/v1", StringComparison.OrdinalIgnoreCase);
        var basePath = marker >= 0 ? path[..marker] : string.Empty;

        modelsUri = new UriBuilder(uri)
        {
            Scheme = scheme,
            Path = basePath + "/v1/models",
            Query = string.Empty,
        }.Uri;

        return true;
    }

    /// <summary>解析 OpenAI 兼容的 <c>{ "data": [{ "id": "..." }] }</c>；不认识的形态返回空集。</summary>
    internal static IReadOnlyList<string> ParseModelIds(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object
                    || !item.TryGetProperty("id", out var idProp)
                    || idProp.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var id = idProp.GetString();
                if (!string.IsNullOrWhiteSpace(id) && seen.Add(id))
                {
                    ids.Add(id);
                }
            }

            return ids;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response)
    {
        await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        var buffer = new byte[8192];
        using var memory = new MemoryStream();

        while (true)
        {
            var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (memory.Length + read > MaxBytes)
            {
                break;
            }

            memory.Write(buffer, 0, read);
        }

        return System.Text.Encoding.UTF8.GetString(memory.ToArray());
    }

    private static void WriteResult(bool ok, string message, ModelsCommandData? data)
    {
        var payload = new ModelsCommandResult { Ok = ok, Message = message, Data = data };
        var json = JsonSerializer.Serialize(payload, ModelsCommandJsonContext.Default.ModelsCommandResult);

        // Program 已把 Console.Out 重定向到 stderr，这里必须直接写原始 stdout。
        using var stdout = Console.OpenStandardOutput();
        stdout.Write(System.Text.Encoding.UTF8.GetBytes(json));
        stdout.WriteByte((byte)'\n');
        stdout.Flush();
    }
}

/// <summary><c>models</c> 的结果对象（05 §6.3）。</summary>
public sealed record ModelsCommandResult
{
    [JsonPropertyName("ok")]
    public required bool Ok { get; init; }

    [JsonPropertyName("message")]
    public required string Message { get; init; }

    [JsonPropertyName("data")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ModelsCommandData? Data { get; init; }
}

/// <summary>
/// <c>models</c> 的 <c>data</c>：只放候选值，<b>不得出现地址与密钥</b>（05 §6.3 硬性要求 4）。
/// </summary>
public sealed record ModelsCommandData
{
    [JsonPropertyName("choices")]
    public required ModelChoice[] Choices { get; init; }
}

/// <summary>一个模型候选。设置页把它当 <c>constraints.options</c> 的等价物。</summary>
public sealed record ModelChoice
{
    [JsonPropertyName("value")]
    public required string Value { get; init; }

    [JsonPropertyName("label")]
    public required string Label { get; init; }
}

/// <summary><c>models</c> 的结果 JSON 上下文，显式登记以满足 AOT 约束。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(ModelsCommandResult))]
[JsonSerializable(typeof(ModelsCommandData))]
[JsonSerializable(typeof(ModelChoice))]
[JsonSerializable(typeof(ModelChoice[]))]
public partial class ModelsCommandJsonContext : JsonSerializerContext
{
}
