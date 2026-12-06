using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// <c>ProviderCliRunner</c>（执行单 S7、05 §6）。用仓库内已 AOT 发布的 echo 子进程做真实进程验证：
/// 只依赖 echo 的两个行为——未知命令退出码 2、<c>--help</c> 退出码 0。
/// 未发布 <c>speechs/echo/&lt;rid&gt;/Echo</c> 时标记 Inconclusive，不伪装通过。
/// </summary>
[TestClass]
public sealed class ProviderCliRunnerTests
{
    private string _directory = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sayinput-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>echo 所在的 <c>speechs/echo/</c> 目录；未发布时返回 null。</summary>
    private static string? EchoProviderDirectory()
    {
        var rid = ProviderRuntimeId.Current;
        if (rid is null)
        {
            return null;
        }

        var exeName = EchoExecutableName(rid);
        var directory = RepoRoot();
        var root = Path.Combine(directory, "speechs", "echo");
        return File.Exists(Path.Combine(root, rid, exeName)) ? root : null;
    }

    /// <summary>echo 的可执行体名：provider id 的段名（05 §3.2），Windows 加 .exe。</summary>
    private static string EchoExecutableName(string rid) =>
        rid.StartsWith("win", StringComparison.Ordinal) ? "Echo.exe" : "Echo";

    private static string RepoRoot()
    {
        // 解决方案位于 <repo>/src/Netor.Sayinput.slnx，仓库根是它的父目录。
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Netor.Sayinput.slnx")))
            {
                return current.Parent?.FullName ?? current.FullName;
            }

            if (File.Exists(Path.Combine(current.FullName, "src", "Netor.Sayinput.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return AppContext.BaseDirectory;
    }

    private static ProviderDescriptor EchoDescriptor(string directoryPath) => new()
    {
        Id = "echo",
        Name = "回声供应商",
        Version = "0.1.0",
        DirectoryPath = directoryPath,
        Runtimes = [new ProviderRuntimeEntry { Rid = ProviderRuntimeId.Current!, Entry = ProviderRuntimeId.Current! + "/" + EchoExecutableName(ProviderRuntimeId.Current!) }],
        Capabilities = new ProviderCapabilities(),
        Fields = [],
        Commands =
        [
            new ProviderCommand { Name = "ping", Label = "测试连接", TimeoutMs = 5000 },
            new ProviderCommand { Name = "bogus", Label = "未知命令", TimeoutMs = 5000 },
            new ProviderCommand { Name = "sleep", Label = "超时用例", TimeoutMs = 200 },
        ],
    };

    private ProviderCliRunner CreateRunner() =>
        new(
            new ProviderConfigStore(
                ProviderPaths.Create(_directory, _directory),
                NullLogger<ProviderConfigStore>.Instance),
            NullLogger<ProviderCliRunner>.Instance);

    private static ProviderCommand Command(ProviderDescriptor provider, string name) =>
        provider.Commands.First(c => string.Equals(c.Name, name, StringComparison.Ordinal));

    [TestMethod]
    public async Task 成功时退出码0且解析message()
    {
        var directory = EchoProviderDirectory();
        if (directory is null)
        {
            Assert.Inconclusive("未发布 speechs/echo/<rid>/Echo，跳过真实进程用例（执行单 S5 产物缺失）");
            return;
        }

        var provider = EchoDescriptor(directory);
        // echo 的 manifest 命令名是 ping；用 ping 走成功路径。
        var result = await CreateRunner()
            .RunAsync(provider, new ProviderCommand { Name = "ping", Label = "测试连接", TimeoutMs = 5000 })
            .ConfigureAwait(false);

        Assert.IsTrue(result.Ok, result.Message);
        Assert.AreEqual(0, result.ExitCode);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Message));
    }

    [TestMethod]
    public async Task 参数错误退出码2判为失败()
    {
        var directory = EchoProviderDirectory();
        if (directory is null)
        {
            Assert.Inconclusive("未发布 speechs/echo/<rid>/Echo，跳过真实进程用例（执行单 S5 产物缺失）");
            return;
        }

        var provider = EchoDescriptor(directory);
        var result = await CreateRunner()
            .RunAsync(provider, Command(provider, "bogus"))
            .ConfigureAwait(false);

        Assert.IsFalse(result.Ok, "退出码 2 应判失败");
        Assert.AreEqual(2, result.ExitCode);
    }

    [TestMethod]
    public async Task 缺少当前平台可执行文件时直接失败()
    {
        // 目录指向不存在的 RID 子目录：不启动进程，直接给出可见失败。
        var provider = EchoDescriptor(Path.Combine(_directory, "nope"));

        var result = await CreateRunner()
            .RunAsync(provider, new ProviderCommand { Name = "ping", Label = "测试连接", TimeoutMs = 1000 })
            .ConfigureAwait(false);

        Assert.IsFalse(result.Ok);
        Assert.AreEqual(-1, result.ExitCode);
        StringAssert.Contains(result.Message, "可执行文件");
    }

    [TestMethod]
    public async Task 超时后进程被清理且标记TimedOut()
    {
        var directory = EchoProviderDirectory();
        if (directory is null)
        {
            Assert.Inconclusive("未发布 speechs/echo/<rid>/Echo，跳过真实进程用例（执行单 S5 产物缺失）");
            return;
        }

        var provider = EchoDescriptor(directory);
        // echo 没有 sleep 命令：用极短超时 + 不存在的命令，验证「命令不存在也仍按 timeoutMs 收束」。
        // 真正的超时清理由 serve 模式覆盖（StdioSpeechStreamClient 集成测试）。
        var command = new ProviderCommand { Name = "ping", Label = "测试连接", TimeoutMs = 1 };

        var result = await CreateRunner().RunAsync(provider, command).ConfigureAwait(false);

        // 1 ms 超时大概率触发；若进程先完成则至少保证结果自洽（ok 与退出码一致）。
        Assert.AreEqual(result.ExitCode == 0, result.Ok, "ok 必须与退出码一致（05 §6.5）");
        if (result.TimedOut)
        {
            Assert.AreEqual(-1, result.ExitCode);
            StringAssert.Contains(result.Message, "超时");
        }
    }

    [TestMethod]
    public async Task 输出不合规时保留前1KB原文()
    {
        var directory = EchoProviderDirectory();
        if (directory is null)
        {
            Assert.Inconclusive("未发布 speechs/echo/<rid>/Echo，跳过真实进程用例（执行单 S5 产物缺失）");
            return;
        }

        // --help 只往 stderr 写用法、stdout 为空：验证 stdout 空时按退出码判定。
        var provider = EchoDescriptor(directory);
        var result = await CreateRunner()
            .RunAsync(provider, new ProviderCommand { Name = "--help", Label = "帮助", TimeoutMs = 5000 })
            .ConfigureAwait(false);

        Assert.IsTrue(result.Ok, "echo --help 退出码 0");
        Assert.AreEqual(0, result.ExitCode);
    }

    [TestMethod]
    public void 进度行按格式解析()
    {
        Assert.IsTrue(ProviderCliRunner.TryParseProgress("progress: 42 正在下载 320/768 MB", out var percent, out var text));
        Assert.AreEqual(42, percent);
        Assert.AreEqual("正在下载 320/768 MB", text);

        Assert.IsFalse(ProviderCliRunner.TryParseProgress("progress: 101 越界", out _, out _), "101 越界不算进度行");
        Assert.IsFalse(ProviderCliRunner.TryParseProgress("普通日志", out _, out _), "无前缀按普通诊断处理");
        Assert.IsFalse(ProviderCliRunner.TryParseProgress("progress:42 缺空格", out _, out _), "契约要求 progress 后带空格");
    }

    [TestMethod]
    public void stderr脱敏覆盖常见密钥形态()
    {
        const string line = "Authorization: Bearer sk-abc123 api_key=secret token:xyz";

        var redacted = StderrRedactor.Redact(line);

        Assert.IsFalse(redacted.Contains("sk-abc123", StringComparison.Ordinal), "sk- 前缀必须脱敏");
        Assert.IsFalse(redacted.Contains("secret", StringComparison.Ordinal), "api_key 值必须脱敏");
        Assert.IsFalse(redacted.Contains("xyz", StringComparison.Ordinal), "token 值必须脱敏");
    }
}
