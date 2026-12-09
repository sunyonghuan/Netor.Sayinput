using System.Diagnostics;

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// test-connection 命令实现（执行 07 §4）：复用 <see cref="QwenUpstreamClient.ConnectAsync"/>
/// 完成 WS 建连 + <c>session.created</c> 握手探测，成功后立即关闭并释放。
/// 不发 session.update、不送音频、不产生推理计费；输出单行 JSON，任何字段不得含 apiKey。
/// </summary>
internal static class ConnectionCommands
{
    /// <summary>退出码：连接探测成功。</summary>
    private const int ExitOk = 0;

    /// <summary>退出码：参数 / 配置错误（配置不可用或缺必填键）。</summary>
    private const int ExitArgument = 2;

    /// <summary>退出码：连接失败（DNS/TCP/WS/超时/鉴权拒绝）。</summary>
    private const int ExitConnection = 4;

    /// <summary>建连探测总超时 10 s（执行 07 §2.4）。</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 执行 test-connection：加载配置 → 限时建连握手 → 立即收尾 → 写单行结果 JSON。
    /// 成功退 0（data.latencyMs 为建连到确认耗时）；配置不可用或缺 apiKey/model 退 2；
    /// 建连失败或超时退 4（data.stage="connect"，固定脱敏文案）。
    /// </summary>
    /// <param name="args">原始命令行参数（读取 <c>--config</c>）。</param>
    /// <param name="stdout">进程原始 stdout 流（Console.Out 已重定向 stderr）。</param>
    /// <returns>进程退出码：0 / 2 / 4。</returns>
    public static async Task<int> TestConnectionAsync(string[] args, Stream stdout)
    {
        var config = CliSupport.LoadCliConfig(CliSupport.ReadArg(args, "--config"));
        if (config is null)
        {
            await CliSupport.WriteResultAsync(stdout, false, "配置文件不存在或格式非法", null)
                .ConfigureAwait(false);
            return ExitArgument;
        }

        if (string.IsNullOrWhiteSpace(config.ApiKey) || string.IsNullOrWhiteSpace(config.Model))
        {
            await CliSupport.WriteResultAsync(stdout, false, "配置缺少 apiKey 或 model", null)
                .ConfigureAwait(false);
            return ExitArgument;
        }

        var client = new QwenUpstreamClient();
        try
        {
            using var timeout = new CancellationTokenSource(ConnectTimeout);
            var stopwatch = Stopwatch.StartNew();
            await client.ConnectAsync(
                new QwenConfig(config.Endpoint, config.ApiKey, config.Model, config.VoiceId, config.Instructions),
                timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();
            var latencyMs = stopwatch.ElapsedMilliseconds;

            // 探测完成即收尾：优雅关闭 + 释放（DisposeAsync 幂等，finally 兜底再调一次）。
            await client.CloseAsync().ConfigureAwait(false);
            await client.DisposeAsync().ConfigureAwait(false);

            await CliSupport.WriteResultAsync(stdout, true, $"连接成功，握手耗时 {latencyMs} ms", writer =>
            {
                writer.WriteStartObject();
                writer.WriteNumber("latencyMs", latencyMs);
                writer.WriteEndObject();
            }).ConfigureAwait(false);
            return ExitOk;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // 异常细节可能携带请求信息，统一改写为固定脱敏文案（执行 07 §2.3）。
            await CliSupport.WriteResultAsync(stdout, false, "无法连接服务，请检查服务地址、密钥与网络后重试", writer =>
            {
                writer.WriteStartObject();
                writer.WriteString("stage", "connect");
                writer.WriteEndObject();
            }).ConfigureAwait(false);
            return ExitConnection;
        }
        finally
        {
            // 无论成败确保释放；收尾异常一律吞掉，不覆盖已判定的退出码。
            try
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 收尾路径：已释放或已断开。
            }
        }
    }
}