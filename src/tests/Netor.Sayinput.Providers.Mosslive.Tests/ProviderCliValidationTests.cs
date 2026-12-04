using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.Mosslive.Tests;

/// <summary>
/// 配置校验与 <c>models</c> 候选的黑盒验证：只跑 CLI，不建 WebSocket 会话、不产生计费。
/// </summary>
/// <remarks>
/// 子进程的内部类型全部 <c>internal</c>，测试不为它放宽可见性（见 csproj 说明），
/// 因此校验结论一律通过 <c>provider ping</c> / <c>provider models</c> 的退出码与结果 JSON 观察。
/// 配置校验发生在建连之前，所以这些用例不会访问网络。
/// </remarks>
[TestClass]
public sealed class ProviderCliValidationTests
{
    private const int ExitConfigInvalid = 1;

    [TestMethod]
    public async Task 已知不兼容的模型在本地就被拒绝()
    {
        // 真实故障：moss-vl-realtime-1.0 连上 /v1/realtime 后只回 close 1002 invalid control event，
        // 用户看到的只是「语音服务已断开」。必须在拉起会话之前拦住并给出可执行的下一步。
        using var file = ConfigFile.Write(model: "moss-vl-realtime-1.0");

        var result = await RunAsync("ping", file.FilePath).ConfigureAwait(false);

        Assert.AreEqual(ExitConfigInvalid, result.ExitCode);
        Assert.IsFalse(result.Ok);
        StringAssert.Contains(result.Message, "moss-live-1.0");
    }

    [TestMethod]
    public async Task 缺少密钥给出可执行提示()
    {
        using var file = ConfigFile.Write(apiKey: null);

        var result = await RunAsync("ping", file.FilePath).ConfigureAwait(false);

        Assert.AreEqual(ExitConfigInvalid, result.ExitCode);
        StringAssert.Contains(result.Message, "API Key");
    }

    [TestMethod]
    public async Task 地址协议不合法被拒绝()
    {
        using var file = ConfigFile.Write(endpoint: "https://api.mosi.cn/v1/realtime");

        var result = await RunAsync("ping", file.FilePath).ConfigureAwait(false);

        Assert.AreEqual(ExitConfigInvalid, result.ExitCode);
        StringAssert.Contains(result.Message, "wss://");
    }

    [TestMethod]
    public async Task 缺少配置文件参数被拒绝()
    {
        var result = await RunAsync("ping", configPath: null).ConfigureAwait(false);

        Assert.AreEqual(2, result.ExitCode);
        StringAssert.Contains(result.Message, "--config");
    }

    [TestMethod]
    public async Task 损坏的配置被判为不可用()
    {
        using var file = ConfigFile.WriteRaw("{ not json");

        var result = await RunAsync("ping", file.FilePath).ConfigureAwait(false);

        Assert.AreEqual(ExitConfigInvalid, result.ExitCode);
        StringAssert.Contains(result.Message, "JSON");
    }

    [TestMethod]
    public async Task 结果里绝不出现密钥()
    {
        // 05 §6.3 硬性要求 4：CLI 输出不得回显配置值。
        using var file = ConfigFile.Write(apiKey: "sk-secret-should-never-appear");

        var result = await RunAsync("ping", file.FilePath).ConfigureAwait(false);

        Assert.IsFalse(result.RawStdout.Contains("sk-secret", StringComparison.Ordinal));
        Assert.IsFalse(result.RawStderr.Contains("sk-secret", StringComparison.Ordinal));
    }

    private static async Task<CliResult> RunAsync(string command, string? configPath)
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
        if (!string.IsNullOrEmpty(configPath))
        {
            startInfo.ArgumentList.Add("--config");
            startInfo.ArgumentList.Add(configPath);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("CLI 未能启动");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        // 校验类用例在建连前就会返回；给 20 s 只为覆盖「意外真的去建连」的超时。
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("CLI 未在 20 s 内退出（可能意外发起了网络请求）");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        var (ok, message) = ParseResult(stdout);
        return new CliResult(process.ExitCode, ok, message, stdout, stderr);
    }

    /// <summary>解析单行结果 JSON；解析不出时按失败处理。</summary>
    private static (bool Ok, string Message) ParseResult(string stdout)
    {
        var line = stdout
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault();

        if (string.IsNullOrEmpty(line))
        {
            return (false, string.Empty);
        }

        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var ok = root.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
            var message = root.TryGetProperty("message", out var msgProp) && msgProp.ValueKind == JsonValueKind.String
                ? msgProp.GetString() ?? string.Empty
                : string.Empty;

            return (ok, message);
        }
        catch (JsonException)
        {
            return (false, string.Empty);
        }
    }

    private readonly record struct CliResult(
        int ExitCode,
        bool Ok,
        string Message,
        string RawStdout,
        string RawStderr);
}
