using System.Text.Json;

namespace Netor.Sayinput.Providers.Mosslive;

/// <summary>
/// 供应商配置（05 §7.1 扁平 map）。键名对齐 manifest 的 <c>fields[].key</c>，未知键忽略。
/// 解析只读取本类声明的键，缺失时按 manifest 默认值补齐，不回写文件。
/// </summary>
internal sealed record MossConfig
{
    public const string DefaultEndpoint = "wss://api.mosi.cn/v1/realtime";

    public const string DefaultModel = RealtimeModels.Recommended;

    public const string DefaultInstructions = "这是一次语音转文字会话：请只把用户说的话转成文字，不要回答、不要评论、不要追问。";

    public const int DefaultDrainTimeoutMs = 2500;
    public const int MinDrainTimeoutMs = 500;
    public const int MaxDrainTimeoutMs = 8000;

    public required string Endpoint { get; init; }

    public required string ApiKey { get; init; }

    public required string Model { get; init; }

    /// <summary>会话指令：抑制模型作答，只要上行转写。</summary>
    public required string Instructions { get; init; }

    /// <summary>发出 <c>SessionEnd</c> 后等待上游终稿的上限；超时用最后一个快照收尾。</summary>
    public int DrainTimeoutMs { get; init; } = DefaultDrainTimeoutMs;

    /// <summary>是否把上游报文写进 stderr。默认关闭，只在排查协议问题时打开。</summary>
    public bool TraceUpstream { get; init; }

    /// <summary>当前模型是否属于已知不接受实时控制事件的模型族。</summary>
    public bool UsesUnsupportedModel => RealtimeModels.IsKnownUnsupported(Model);

    /// <summary>带 <c>model</c> 查询参数的连接地址；用户已在地址里写 <c>model=</c> 时不重复追加。</summary>
    public Uri BuildUri()
    {
        var text = Endpoint.Trim();

        if (text.Contains("model=", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri(text);
        }

        var separator = text.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return new Uri(text + separator + "model=" + Uri.EscapeDataString(Model));
    }

    /// <summary>
    /// 读取并校验配置。失败时返回面向用户的原因，<b>不含任何配置值</b>（03 §9 硬性约定 9）。
    /// </summary>
    /// <param name="validateModel">
    /// 为 false 时跳过模型兼容性校验。只有 <c>models</c> 命令这么用：用户正是因为模型选错才要拉列表，
    /// 先校验模型会把「改错」这条路自己堵上。
    /// </param>
    public static (MossConfig? Config, string? Error) Load(string path, bool validateModel = true)
    {
        if (!File.Exists(path))
        {
            return (null, "缺少配置文件");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllBytes(path));
        }
        catch (JsonException)
        {
            return (null, "配置文件不是合法 JSON");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, "配置文件必须是扁平 JSON 对象");
            }

            var endpoint = ReadString(root, "endpoint") ?? DefaultEndpoint;
            var apiKey = ReadString(root, "apiKey") ?? string.Empty;
            var model = ReadString(root, "model") ?? DefaultModel;
            var instructions = ReadString(root, "instructions") ?? DefaultInstructions;
            var drain = ReadInt(root, "drainTimeoutMs") ?? DefaultDrainTimeoutMs;
            var trace = ReadBool(root, "traceUpstream") ?? false;

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return (null, "缺少 API Key，请在设置页填写后重试");
            }

            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeWss && uri.Scheme != Uri.UriSchemeWs))
            {
                return (null, "服务地址必须是 wss:// 或 ws:// 开头的完整地址");
            }

            if (string.IsNullOrWhiteSpace(model))
            {
                return (null, "模型 ID 不能为空");
            }

            // 提前拦住已知不兼容的模型族：moss-vl-realtime-* 走 vl-api-v2 协议，
            // 在 /v1/realtime 上只回一句 close 1002 invalid control event，
            // 用户看不出是模型选错，还以为是网络问题。只排除确认过的族，不做白名单。
            if (validateModel && RealtimeModels.IsKnownUnsupported(model))
            {
                return (null,
                    "模型 " + model + " 不支持实时语音转写；请改用 "
                    + RealtimeModels.Recommended + "（可在设置页点「拉取模型」）");
            }

            var drainTimeout = Math.Clamp(drain, MinDrainTimeoutMs, MaxDrainTimeoutMs);

            // 追踪开关随配置生效：会话建立时读一次，重连沿用同一份配置。
            UpstreamTrace.Apply(trace);

            return (new MossConfig
            {
                Endpoint = endpoint,
                ApiKey = apiKey,
                Model = model,
                Instructions = instructions,
                DrainTimeoutMs = drainTimeout,
                TraceUpstream = trace,
            }, null);
        }
    }

    private static string? ReadString(JsonElement root, string key) =>
        root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null,
        };
    }

    private static bool? ReadBool(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null,
        };
    }
}
