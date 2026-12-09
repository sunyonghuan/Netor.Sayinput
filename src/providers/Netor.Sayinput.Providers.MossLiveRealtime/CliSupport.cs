using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// CLI 命令通用支撑（07 定稿 §2.1）：参数读取、配置加载、单行 JSON 结果输出与 HTTP 基址推导。
/// 与 serve 的 LoadConfigAsync 同构但独立实现，不动 serve 路径任何文件；
/// 全部使用 BCL（JsonDocument / Utf8JsonWriter 手工构造），不新建 DTO 与 JsonSerializerContext，AOT 安全。
/// </summary>
internal static class CliSupport
{
    /// <summary>
    /// 从命令行参数中读取指定选项的值：遍历 <paramref name="args"/> 找到与
    /// <paramref name="name"/>（含 <c>--</c> 前缀，如 <c>--config</c>）完全相等的项，返回其后一个值；
    /// 选项缺失或位于末尾无值时返回 null，由调用方按参数错（退 2）处理。
    /// </summary>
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
    /// 用 JsonDocument 读取 CLI 配置文件中的 endpoint / apiKey / model / voiceId / instructions
    /// 五个可选字符串属性（缺失或非字符串一律 null）。
    /// 路径为空、文件不存在、不可读、JSON 损坏或根非对象时返回 null；异常细节不落日志（脱敏约定）。
    /// </summary>
    public static CliConfig? LoadCliConfig(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var root = doc.RootElement;
            return new CliConfig(
                ReadString(root, "endpoint"),
                ReadString(root, "apiKey"),
                ReadString(root, "model"),
                ReadString(root, "voiceId"),
                ReadString(root, "instructions"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// 向原始 stdout 流写单行结果 JSON：<c>{"ok":bool,"message":string,"data":{...}}</c>。
    /// 用 ArrayBufferWriter + Utf8JsonWriter 手工构造（AOT 安全，不经反射序列化）；
    /// <paramref name="writeData"/> 为 null 时 data 为空对象，否则由回调在 data 对象内写属性。
    /// UTF-8 无 BOM 写出后追加换行并 Flush；StreamWriter 以 leaveOpen:true 构造，不关闭底层流。
    /// 注意：Console.Out 已被 Program 重定向到 stderr，必须经保存的原始 stdout 流写出。
    /// </summary>
    public static async Task WriteResultAsync(
        Stream stdout, bool ok, string message, Action<Utf8JsonWriter>? writeData)
    {
        var buffer = new ArrayBufferWriter<byte>();
        await using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteBoolean("ok", ok);
            json.WriteString("message", message);
            json.WritePropertyName("data");
            json.WriteStartObject();
            writeData?.Invoke(json);
            json.WriteEndObject();
            json.WriteEndObject();
            await json.FlushAsync().ConfigureAwait(false);
        }

        // leaveOpen: true——stdout 归进程所有，写完不关闭底层流。
        await using var writer = new StreamWriter(stdout, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync(Encoding.UTF8.GetString(buffer.WrittenSpan)).ConfigureAwait(false);
        await writer.WriteAsync('\n').ConfigureAwait(false);
        await writer.FlushAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 从 realtime WebSocket 端点推导 HTTP 基址：wss→https、ws→http，https/http 原样，
    /// 其余 scheme 或非法地址返回 null。只保留 scheme://host[:port]（丢弃路径与查询串，
    /// 默认端口省略，IPv6 主机保留方括号），供目录 / 校验类 REST 请求拼接使用。
    /// </summary>
    public static string? DeriveHttpBase(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var scheme = uri.Scheme switch
        {
            "wss" => "https",
            "ws" => "http",
            "https" or "http" => uri.Scheme,
            _ => null,
        };
        if (scheme is null)
        {
            return null;
        }

        // GetLeftPart(Authority) 自带原 scheme 前缀与规范化 host[:port]，替换 scheme 即得基址。
        var authority = uri.GetLeftPart(UriPartial.Authority);
        return scheme + authority[uri.Scheme.Length..];
    }

    /// <summary>读可选字符串属性：缺失或非字符串一律 null，不抛异常。</summary>
    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>
/// CLI 配置快照：五个可选字符串字段，与 serve 的 ProviderConfig 同构但独立定义，
/// 仅供 CLI 命令使用，不影响 serve 路径。
/// </summary>
internal sealed record CliConfig(
    string? Endpoint,
    string? ApiKey,
    string? Model,
    string? VoiceId,
    string? Instructions);