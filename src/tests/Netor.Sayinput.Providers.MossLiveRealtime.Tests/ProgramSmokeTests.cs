using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

/// <summary>
/// moss-live-realtime 子进程入口的黑盒烟测：只验证命令行分发与退出码约定
/// （无参数 / 未知命令 → 2；已登记未实现命令 → 3 + 单行占位 JSON），
/// 不建网络连接、不触发计费。
/// </summary>
/// <remarks>
/// 子进程内部类型全部 <c>internal</c>，测试不为它放宽可见性（见 csproj 说明），
/// 因此结论一律通过可执行体的退出码与 stdout / stderr 观察。
/// </remarks>
[TestClass]
public sealed class ProgramSmokeTests
{
    /// <summary>用法错误退出码（03 §9 退出码约定）。</summary>
    private const int ExitArgument = 2;

    /// <summary>协议 / 实现层错误退出码（notImplemented）。</summary>
    private const int ExitProtocol = 3;

    /// <summary>无参数启动应返回用法错误：退出码 2，stderr 给出用法提示。</summary>
    [TestMethod]
    public async Task NoArgs_ReturnsExit2()
    {
        var result = await RunAsync().ConfigureAwait(false);

        Assert.AreEqual(ExitArgument, result.ExitCode);
        StringAssert.Contains(result.Stderr, "用法");
    }

    /// <summary>未知命令应返回用法错误：退出码 2。</summary>
    [TestMethod]
    public async Task UnknownCommand_ReturnsExit2()
    {
        var result = await RunAsync("bogus").ConfigureAwait(false);

        Assert.AreEqual(ExitArgument, result.ExitCode);
    }

    /// <summary>
    /// 五命令全部接线后，缺 --config 的 test-conversation 应返回参数退出码 2，
    /// 且 stdout 恰好一行 JSON：{"ok":false,"message":...,"data":{}}。
    /// </summary>
    [TestMethod]
    public async Task MissingConfig_ReturnsExit2WithJson()
    {
        var result = await RunAsync("test-conversation").ConfigureAwait(false);

        Assert.AreEqual(ExitArgument, result.ExitCode);

        // stdout 只允许单行 JSON：按行拆分（去掉空行与首尾空白）后必须恰好一行。
        var lines = result.Stdout.Split(
            '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.AreEqual(1, lines.Length, "stdout 应恰好一行 JSON，实际：" + result.Stdout);

        // 用 JsonDocument 逐字段断言，不依赖内部类型或反射序列化。
        using var document = JsonDocument.Parse(lines[0]);
        var root = document.RootElement;
        Assert.AreEqual(JsonValueKind.Object, root.ValueKind);
        Assert.IsFalse(root.GetProperty("ok").GetBoolean(), "ok 应为 false");
        Assert.IsTrue(root.TryGetProperty("message", out _), "应含 message 字段");
    }

    /// <summary>一次黑盒运行的观察结果。</summary>
    private sealed record CliResult(int ExitCode, string Stdout, string Stderr);

    /// <summary>以给定参数启动被测子进程，重定向三流并等待退出（10 s 超时保护）。</summary>
    private static async Task<CliResult> RunAsync(params string[] args)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = FindExecutablePath(),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("被测子进程未能启动");

        // 立即关闭 stdin，避免子进程将来读 stdin 时挂起。
        process.StandardInput.Close();

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        // 烟测用例都应在毫秒级返回；10 s 只为兜底「意外阻塞」的失败路径。
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("子进程未在 10 s 内退出");
            throw; // 不可达：Assert.Fail 必抛异常。
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new CliResult(process.ExitCode, stdout, stderr);
    }

    /// <summary>
    /// 定位被测子进程可执行体：
    /// <c>src/providers/Netor.Sayinput.Providers.MossLiveRealtime/bin/&lt;Debug|Release&gt;/net10.0/MossLiveRealtime.exe</c>。
    /// 找不到时抛 <see cref="InvalidOperationException"/>（须先构建被测工程）。
    /// </summary>
    private static string FindExecutablePath()
    {
        var configuration = AppContext.BaseDirectory.Contains(
            Path.DirectorySeparatorChar + "Debug" + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase)
            ? "Debug"
            : "Release";

        var name = OperatingSystem.IsWindows() ? "MossLiveRealtime.exe" : "MossLiveRealtime";
        var path = Path.Combine(
            FindRepoRoot(),
            "src",
            "providers",
            "Netor.Sayinput.Providers.MossLiveRealtime",
            "bin",
            configuration,
            "net10.0",
            name);

        if (!File.Exists(path))
        {
            throw new InvalidOperationException("找不到被测子进程：" + path);
        }

        return path;
    }

    /// <summary>从测试输出目录向上找含 <c>src/Netor.Sayinput.slnx</c> 的仓库根。</summary>
    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "Netor.Sayinput.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException(
            "从 " + AppContext.BaseDirectory + " 向上找不到含 src/Netor.Sayinput.slnx 的仓库根");
    }
}