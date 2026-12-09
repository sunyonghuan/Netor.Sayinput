using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// CLI 命令共用的配置快照（执行 07 §2.1）：
/// 五个属性均可选，缺失或非字符串时为 null，由调用方按命令语义判定必填项。
/// </summary>
/// <param name="Endpoint">上游 WebSocket 端点（wss/ws/http/https）。</param>
/// <param name="ApiKey">访问凭据；任何输出不得回显。</param>
/// <param name="Model">realtime 模型 ID。</param>
/// <param name="VoiceId">音色 ID。</param>
/// <param name="Instructions">会话系统指令。</param>
internal sealed record CliConfig(
    string? Endpoint,
    string? ApiKey,
    string? Model,
    string? VoiceId,
    string? Instructions);

/// <summary>
/// CLI 命令支撑工具（执行 07 §2.1）：参数读取、配置加载、单行 JSON 结果输出与 HTTP 基址推导。
/// 全部 BCL-only、Utf8JsonWriter/JsonDocument 手工读写，不新建 DTO 与 JsonSerializerContext（AOT 安全）。
/// </summary>
internal static class CliSupport
{
    /// <summary>
    /// 从命令行参数中读取指定开关的下一个值（如 <c>ReadArg(args, "--config")</c>）。
    /// 开关缺失或其后没有值时返回 null，由调用方决定退出码。
    /// </summary>
    /// <param name="args">原始命令行参数。</param>
    /// <param name="name">完整开关名，含前导 <c>--</c>。</param>
    /// <returns>开关后的值；缺失返回 null。</returns>
    public static string? ReadArg(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.Ordinal))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>
    /// 加载 CLI 配置文件：用 JsonDocument 读取 endpoint/apiKey/model/voiceId/instructions
    /// 五个可选字符串属性（缺失或非字符串为 null）。
    /// 路径为空、文件不存在、JSON 损坏或根非对象一律返回 null；异常细节不落日志（脱敏，执行 07 §2.3）。
    /// </summary>
    /// <param name="path">配置文件路径，可为 null。</param>
    /// <returns>配置快照；不可用时返回 null。</returns>
    public static CliConfig? LoadCliConfig(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var root = document.RootElement;
            return new CliConfig(
                ReadOptionalString(root, "endpoint"),
                ReadOptionalString(root, "apiKey"),
                ReadOptionalString(root, "model"),
                ReadOptionalString(root, "voiceId"),
                ReadOptionalString(root, "instructions"));
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 向原始 stdout 流写单行结果 JSON：<c>{"ok":bool,"message":string,"data":{...}}</c>。
    /// 用 ArrayBufferWriter + Utf8JsonWriter 手工构造（不新建 DTO/JsonSerializerContext，AOT 安全），
    /// UTF-8 无 BOM 写出后追加换行并 Flush；StreamWriter 以 leaveOpen:true 构造，不关闭底层流。
    /// </summary>
    /// <param name="stdout">进程原始 stdout 流（Console.Out 已重定向 stderr）。</param>
    /// <param name="ok">命令是否成功，须与退出码一致。</param>
    /// <param name="message">人类可读说明，不得含 apiKey。</param>
    /// <param name="writeData">写出 data 对象（含花括号）的回调；为 null 时 data 为空对象。</param>
    public static async Task WriteResultAsync(
        Stream stdout, bool ok, string message, Action<Utf8JsonWriter>? writeData)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteBoolean("ok", ok);
            json.WriteString("message", message);
            json.WritePropertyName("data");
            if (writeData is null)
            {
                json.WriteStartObject();
                json.WriteEndObject();
            }
            else
            {
                writeData(json);
            }

            json.WriteEndObject();
        }

        // leaveOpen: true——stdout 归进程所有，写完不关闭底层流；显式 UTF-8 无 BOM。
        await using var writer = new StreamWriter(
            stdout, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true);
        await writer.WriteAsync(Encoding.UTF8.GetString(buffer.WrittenSpan)).ConfigureAwait(false);
        await writer.WriteAsync('\n').ConfigureAwait(false);
        await writer.FlushAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 从 WebSocket 端点推导 HTTP 基址：wss→https、ws→http，https/http 原样，其余 scheme 返回 null。
    /// 只保留 scheme://host[:port]（丢弃路径与查询串）；null/空白或非法绝对地址返回 null。
    /// </summary>
    /// <param name="endpoint">配置中的端点地址，可为 null。</param>
    /// <returns>HTTP 基址；不可推导时返回 null。</returns>
    public static string? DeriveHttpBase(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return null;
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var scheme = uri.Scheme switch
        {
            "wss" => "https",
            "ws" => "http",
            "https" => "https",
            "http" => "http",
            _ => null,
        };
        if (scheme is null)
        {
            return null;
        }

        // Authority 含 host[:port]（非默认端口才带端口，IPv6 自带方括号），天然丢弃路径与查询串。
        return scheme + "://" + uri.Authority;
    }

    /// <summary>读取对象上的可选字符串属性：缺失或值非字符串时返回 null。</summary>
    private static string? ReadOptionalString(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }
}
