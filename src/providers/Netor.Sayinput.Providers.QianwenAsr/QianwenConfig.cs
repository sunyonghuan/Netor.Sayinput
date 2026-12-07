using System.Text.Json;

namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>
/// 供应商配置（05 §7.1 扁平 map）。键名对齐 manifest 的 <c>fields[].key</c>，未知键忽略。
/// 解析只读取本类声明的键，缺失时按 manifest 默认值补齐，不回写文件。
/// </summary>
internal sealed record QianwenConfig
{
    public const string DefaultEndpoint = "wss://maas.qianwenaiapi.com/api-ws/v1/inference";

    public const string DefaultModel = QianwenModels.Recommended;

    /// <summary><c>auto</c> 表示不向服务端提示语种，由模型自行判断。</summary>
    public const string DefaultLanguage = "zh";

    public const int DefaultMaxSentenceSilence = 1300;
    public const int MinMaxSentenceSilence = 200;
    public const int MaxMaxSentenceSilence = 6000;

    public const int DefaultDrainTimeoutMs = 2500;
    public const int MinDrainTimeoutMs = 500;
    public const int MaxDrainTimeoutMs = 8000;

    /// <summary>热词权重：百炼 vocabulary 取整数权重，4 为文档示例常用值。</summary>
    public const int HotwordWeight = 4;

    public required string Endpoint { get; init; }

    public required string ApiKey { get; init; }

    public required string Model { get; init; }

    public required string Language { get; init; }

    /// <summary>服务端判句所需的静音毫秒数；过小会把一句话切成多段。</summary>
    public int MaxSentenceSilenceMs { get; init; } = DefaultMaxSentenceSilence;

    /// <summary>是否让服务端去掉口语赘词。默认关闭，交给本地整理环节。</summary>
    public bool DisfluencyRemoval { get; init; }

    /// <summary>发出 <c>finish-task</c> 后等待上游终稿的上限；超时用最后一个快照收尾。</summary>
    public int DrainTimeoutMs { get; init; } = DefaultDrainTimeoutMs;

    /// <summary>是否把上游报文写进 stderr。默认关闭，只在排查协议问题时打开。</summary>
    public bool TraceUpstream { get; init; }

    /// <summary>是否上送语言提示。</summary>
    public bool HasLanguageHint => !string.Equals(Language, "auto", StringComparison.OrdinalIgnoreCase);

    /// <summary>连接地址；模型 ID 走 run-task 的 payload，不拼进查询串。</summary>
    public Uri BuildUri() => new(Endpoint.Trim());

    /// <summary>
    /// 读取并校验配置。失败时返回面向用户的原因，<b>不含任何配置值</b>（03 §9 硬性约定 9）。
    /// </summary>
    /// <param name="validateModel">
    /// 为 false 时跳过模型兼容性校验。只有 <c>models</c> 命令这么用：用户正是因为模型选错才要重选，
    /// 先校验会把「改错」这条路自己堵上。
    /// </param>
    public static (QianwenConfig? Config, string? Error) Load(string path, bool validateModel = true)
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
            var language = ReadString(root, "language") ?? DefaultLanguage;
            var silence = ReadInt(root, "maxSentenceSilence") ?? DefaultMaxSentenceSilence;
            var disfluency = ReadBool(root, "disfluencyRemoval") ?? false;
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

            // 提前拦住已知不兼容的模型族：fun-asr / paraformer 走另一套协议与鉴权路径，
            // 配置在 Message 接口上只会收到鉴权或报文错误，用户看不出是模型选错。只排除确认过的族。
            if (validateModel && QianwenModels.IsKnownUnsupported(model))
            {
                return (null,
                    "模型 " + model + " 不支持本接口的实时转写；请改用 "
                    + QianwenModels.Recommended + "（可在设置页点「取回模型」）");
            }

            var config = new QianwenConfig
            {
                Endpoint = endpoint,
                ApiKey = apiKey,
                Model = model,
                Language = language,
                MaxSentenceSilenceMs = Math.Clamp(silence, MinMaxSentenceSilence, MaxMaxSentenceSilence),
                DisfluencyRemoval = disfluency,
                DrainTimeoutMs = Math.Clamp(drain, MinDrainTimeoutMs, MaxDrainTimeoutMs),
                TraceUpstream = trace,
            };

            // 追踪开关随配置生效：会话建立时读一次，重连沿用同一份配置。
            UpstreamTrace.Apply(trace);

            return (config, null);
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
