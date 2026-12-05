using System.Text.Json;
using System.Text.Json.Serialization;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>
/// CLI 命令 <c>ping</c>：用当前配置真实建连一次（run-task 到 task-started）并立即收尾，
/// 验证地址、密钥与模型可用。stdout 只输出单行结果 JSON（05 §6.3），日志走 stderr，退出码按 05 §6.5。
/// </summary>
internal static class PingCommand
{
    private const int ExitOk = 0;
    private const int ExitConfigInvalid = 1;
    private const int ExitArgument = 2;
    private const int ExitNetwork = 4;

    public static async Task<int> RunAsync(string[] args)
    {
        var configPath = Program.ReadConfigPath(args);
        if (string.IsNullOrWhiteSpace(configPath))
        {
            WriteResult(ok: false, message: "缺少 --config 参数", data: null);
            return ExitArgument;
        }

        var (config, error) = QianwenConfig.Load(configPath);
        if (config is null)
        {
            // 配置不可用：退出码 1（05 §6.5）。
            WriteResult(ok: false, message: error ?? "配置不可用", data: null);
            return ExitConfigInvalid;
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            await using var client = new QianwenAsrClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await client.ConnectAsync(config, hotwords: null, timeout.Token).ConfigureAwait(false);
            await client.CloseAsync().ConfigureAwait(false);

            stopwatch.Stop();
            WriteResult(
                ok: true,
                message: "连接成功，识别任务启动耗时 " + (int)stopwatch.Elapsed.TotalMilliseconds + " ms",
                data: new QianwenCommandData
                {
                    LatencyMs = (int)stopwatch.Elapsed.TotalMilliseconds,
                    Model = config.Model,
                });

            return ExitOk;
        }
        catch (QianwenUpstreamException ex)
        {
            stopwatch.Stop();
            return Fail(ex.Code, ex.Message);
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Net.WebSockets.WebSocketException)
        {
            stopwatch.Stop();
            return Fail(SpeechErrorCode.ProviderConnectFailed, "连接语音服务失败");
        }
    }

    private static int Fail(int code, string message)
    {
        WriteResult(ok: false, message: message, data: null);

        // 03 §5.7：连接类 → 网络失败（4，可重试）；鉴权/配置类 → 校验失败（1）。
        return code switch
        {
            SpeechErrorCode.ProviderAuthFailed => ExitConfigInvalid,
            SpeechErrorCode.ProviderConfigInvalid => ExitConfigInvalid,
            SpeechErrorCode.UpstreamTimeout => ExitNetwork,
            _ => ExitNetwork,
        };
    }

    private static void WriteResult(bool ok, string message, QianwenCommandData? data)
    {
        var payload = new QianwenCommandResult { Ok = ok, Message = message, Data = data };
        var json = JsonSerializer.Serialize(payload, QianwenCommandJsonContext.Default.QianwenCommandResult);

        // Program 已把 Console.Out 重定向到 stderr，这里必须直接写原始 stdout。
        using var stdout = Console.OpenStandardOutput();
        stdout.Write(System.Text.Encoding.UTF8.GetBytes(json));
        stdout.WriteByte((byte)'\n');
        stdout.Flush();
    }
}

/// <summary>
/// CLI 结果对象（05 §6.3）。用强类型而非 <c>Dictionary&lt;string, object&gt;</c>：
/// Native AOT 下 <c>object</c> 没有可用序列化元数据（AGENTS.md §6.1）。
/// </summary>
public sealed record QianwenCommandResult
{
    [JsonPropertyName("ok")]
    public required bool Ok { get; init; }

    [JsonPropertyName("message")]
    public required string Message { get; init; }

    [JsonPropertyName("data")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public QianwenCommandData? Data { get; init; }
}

/// <summary><c>ping</c> 的 <c>data</c> 载荷。**不得出现 API Key**（05 §6.3 硬性要求 4）。</summary>
public sealed record QianwenCommandData
{
    [JsonPropertyName("latencyMs")]
    public required int LatencyMs { get; init; }

    [JsonPropertyName("model")]
    public required string Model { get; init; }
}

/// <summary>qianwen-asr 的 CLI 结果 JSON 上下文，显式登记全部类型以满足 AOT 约束。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(QianwenCommandResult))]
[JsonSerializable(typeof(QianwenCommandData))]
public partial class QianwenCommandJsonContext : JsonSerializerContext
{
}
