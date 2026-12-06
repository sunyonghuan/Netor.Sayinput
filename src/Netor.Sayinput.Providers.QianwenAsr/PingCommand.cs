using System.Text.Json;
using System.Text.Json.Serialization;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>
/// CLI 命令 <c>ping</c>：用当前配置真实跑一轮「建连 → 送音频 → 收尾 → 拿 task-finished」，
/// 验证地址、密钥、模型与上行通路可用。stdout 只输出单行结果 JSON（05 §6.3），日志走 stderr，退出码按 05 §6.5。
/// </summary>
internal static class PingCommand
{
    private const int ExitOk = 0;
    private const int ExitConfigInvalid = 1;
    private const int ExitArgument = 2;
    private const int ExitNetwork = 4;

    /// <summary>
    /// 测试用的静音帧数（5 × 40 ms = 200 ms）。
    /// <para>
    /// 不能用真实语音（测试连接不应依赖麦克风），又必须真的推送音频：
    /// 实测有些模型能把 <c>run-task</c> 走到 <c>task-started</c>，却在收到音频帧后才逐帧报错，
    /// 只测到握手就宣布成功等于给用户一个假绿灯。
    /// </para>
    /// </summary>
    private const int PingSilenceFrames = 5;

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
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await client.ConnectAsync(config, hotwords: null, timeout.Token).ConfigureAwait(false);

            // 只建连到 task-started 就宣布成功是个语义陷阱：实测 qwen3-asr-flash-realtime
            // 能连上、task-started 也回，但一送音频就逐帧回 invalid_value，全程没有一句文本。
            // 设置页「测试连接」因此报“成功”，用户去说话却每句都收到“这句没听清”。
            // 这里补送一小段静音并走完 finish-task，至少验证「上行音频 → 收尾 → task-finished」
            // 整条通路是通的。
            var silence = new byte[SpeechFrameType.AudioChunkBytes];
            for (var i = 0; i < PingSilenceFrames; i++)
            {
                await client.SendAudioAsync(silence, timeout.Token).ConfigureAwait(false);
            }

            await client.FinishAsync(timeout.Token).ConfigureAwait(false);

            // 服务端会先回 task-finished；出错则回 task-failed，或把错误夹在 result-generated 里。
            // 两种都必须算失败，否则测试连接又把不可用的模型报成可用。
            string? upstreamError = null;
            await foreach (var evt in client.Events.ReadAllAsync(timeout.Token).ConfigureAwait(false))
            {
                if (evt.Kind == QianwenEventKind.Error)
                {
                    upstreamError = evt.Text;
                    break;
                }

                if (evt.Kind is QianwenEventKind.Finished or QianwenEventKind.Disconnected)
                {
                    break;
                }
            }

            if (upstreamError is not null)
            {
                throw new QianwenUpstreamException(SpeechErrorCode.ProviderConfigInvalid, upstreamError);
            }

            await client.CloseAsync().ConfigureAwait(false);

            stopwatch.Stop();
            WriteResult(
                ok: true,
                message: "连接成功，已完整收发一轮音频，耗时 " + (int)stopwatch.Elapsed.TotalMilliseconds + " ms",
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

    /// <summary>
    /// 失败收尾：先写结果 JSON，再按 03 §5.7 把错误码换成退出码。
    /// </summary>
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
