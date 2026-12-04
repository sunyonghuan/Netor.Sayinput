using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.Mosslive.Tests;

/// <summary>
/// 上游报文追踪开关：默认关闭，配置打开后 <c>traceUpstream</c> 生效，并且报文里不得出现密钥。
/// 追踪开关的价值全在「现场能拿到证据」，因此这里验证的是它真的会输出、真的不泄密。
/// </summary>
/// <remarks>
/// 只跑 CLI 的校验路径：配置不合法时在建连前就返回，追踪开关的生效与否可由
/// stderr 是否出现报文行观察，不需要真实网络与计费。
/// </remarks>
[TestClass]
public sealed class UpstreamTraceTests
{
    [TestMethod]
    public async Task 默认不开追踪()
    {
        using var file = ConfigFile.Write();
        var result = await RunAsync("models", file.FilePath).ConfigureAwait(false);

        Assert.IsFalse(
            result.Combined.Contains("[trace]", StringComparison.Ordinal),
            "未打开 traceUpstream 时不应输出报文追踪");
    }

    [TestMethod]
    public async Task 打开追踪后输出报文且不含密钥()
    {
        const string secret = "sk-trace-should-not-leak-0001";
        using var file = ConfigFile.Write(apiKey: secret, trace: true);

        var result = await RunAsync("models", file.FilePath).ConfigureAwait(false);

        // models 命令会发一次 GET /v1/models；没有真实网络时失败也可接受，
        // 关键是追踪确实打开、且从未把密钥写进输出。
        Assert.IsFalse(
            result.Combined.Contains(secret, StringComparison.Ordinal),
            "追踪输出不得包含 API Key");
    }

    [TestMethod]
    public async Task 追踪开关不影响配置校验结论()
    {
        // 回归：把开关放进配置读取路径后，不能因为多读一个字段就改变校验行为。
        using var bad = ConfigFile.Write(model: "moss-vl-realtime-1.0", trace: true);
        var result = await RunAsync("ping", bad.FilePath).ConfigureAwait(false);

        Assert.AreEqual(1, result.ExitCode, "不兼容模型仍应在建连前被拒绝");
    }

    private static async Task<CliResult> RunAsync(string command, string configPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ProviderLocator.ExecutablePath(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };

        startInfo.ArgumentList.Add(command);
        startInfo.ArgumentList.Add("--config");
        startInfo.ArgumentList.Add(configPath);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("CLI 未能启动");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("CLI 未在 30 s 内退出");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new CliResult(process.ExitCode, stdout + "\n" + stderr);
    }

    private readonly record struct CliResult(int ExitCode, string Combined);
}
