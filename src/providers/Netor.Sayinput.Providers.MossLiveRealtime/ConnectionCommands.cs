using System.Diagnostics;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// MOSS 建连探测 CLI 命令（执行 07 §4）：test-connection。
/// 复用 <see cref="MossUpstreamClient.ConnectAsync"/>（WS 握手 + attach_session / session_attached），
/// 成功后立即 CloseAsync + DisposeAsync；不发 session.update、不送音频。
/// 结果经 <see cref="CliSupport.WriteResultAsync"/> 写单行 JSON，message/data 不含 apiKey。
/// 退出码：0 成功；2 参数错（配置不可用 / 缺 apiKey 或 model）；4 连接失败或超时。
/// </summary>
internal static class ConnectionCommands
{
    /// <summary>建连总超时（07 定稿 §2.4：test-connection 内部 10s）。</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// test-connection 命令：建连到 session_attached 确认即视为成功，
    /// data.latencyMs 为建连到确认的耗时（Stopwatch）；随后优雅关闭并释放。
    /// 配置不可用退 2；apiKey / model 空白退 2；
    /// <see cref="InvalidOperationException"/> / <see cref="OperationCanceledException"/>（含超时）
    /// 退 4（data.stage="connect"，固定文案不携带异常细节）；finally 中 DisposeAsync 吞异常收尾。
    /// </summary>
    /// <param name="args">原始命令行参数（读取 --config）。</param>
    /// <param name="stdout">进程原始 stdout 流。</param>
    /// <returns>退出码：0 成功；2 参数错；4 连接失败或超时。</returns>
    public static async Task<int> TestConnectionAsync(string[] args, Stream stdout)
    {
        var config = CliSupport.LoadCliConfig(CliSupport.ReadArg(args, "--config"));
        if (config is null)
        {
            await CliSupport.WriteResultAsync(stdout, false, "配置文件不存在或格式非法", null).ConfigureAwait(false);
            return 2;
        }

        if (string.IsNullOrWhiteSpace(config.ApiKey) || string.IsNullOrWhiteSpace(config.Model))
        {
            await CliSupport.WriteResultAsync(stdout, false, "配置缺少 apiKey 或 model", null).ConfigureAwait(false);
            return 2;
        }

        var client = new MossUpstreamClient();
        try
        {
            var stopwatch = Stopwatch.StartNew();
            using var timeout = new CancellationTokenSource(ConnectTimeout);
            await client.ConnectAsync(
                new MossConfig(config.Endpoint, config.ApiKey, config.Model, config.VoiceId, config.Instructions),
                timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();

            // 建连确认即成功：立即优雅关闭，不发 session.update、不送音频（07 定稿 §4）。
            await client.CloseAsync().ConfigureAwait(false);
            await CliSupport.WriteResultAsync(
                stdout, true, "已建立实时连接并完成会话附着",
                json => json.WriteNumber("latencyMs", stopwatch.ElapsedMilliseconds)).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // 异常统一改写为固定文案（脱敏约定）：不回显异常消息与请求细节。
            await CliSupport.WriteResultAsync(
                stdout, false, "连接上游实时服务失败或超时",
                json => json.WriteString("stage", "connect")).ConfigureAwait(false);
            return 4;
        }
        finally
        {
            // DisposeAsync 幂等：成功路径已 CloseAsync，此处统一释放；收尾异常不影响已确定的退出码。
            try
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 收尾阶段吞异常（07 定稿 §4）。
            }
        }
    }
}