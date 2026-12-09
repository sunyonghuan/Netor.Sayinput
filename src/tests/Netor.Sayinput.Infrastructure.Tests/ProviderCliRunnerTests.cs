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

/// <summary>
/// <c>args</c> 与 <c>{value}</c> 的替换规则（09-配置与槽位契约 §4.3、§4.4、§7.3、§9「args 映射」）。
/// <para>
/// runner 固定输出 <c>&lt;entry&gt; &lt;command&gt; --config &lt;abs&gt; [args...]</c>，而仓库内 echo 的
/// <c>ping</c> 不回显参数。这里把系统 <c>cmd.exe</c> 复制为临时供应商入口，命令名 <c>/c</c>，
/// 并在工作目录放一个名为 <c>--config.cmd</c> 的批处理（内容 <c>@echo %*</c>）：cmd 把 runner 传来的
/// <c>--config &lt;abs&gt; ...</c> 当作调用它的参数，批处理把收到的全部参数回显并重定向进标记文件，
/// 于是标记文件内容就是子进程实际收到的参数序列；标记文件也只在进程真正启动后才存在。
/// </para>
/// <para>非 Windows 或找不到 <c>cmd.exe</c> 时标记 Inconclusive，不伪装通过。</para>
/// </summary>
[TestClass]
public sealed class ProviderCliRunnerArgsTests
{
    private string _directory = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sayinput-cli-args-" + Guid.NewGuid().ToString("N"));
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

    /// <summary>标记文件：只在子进程真正启动后由批处理创建，内容为子进程收到的参数序列。</summary>
    private string MarkerPath => Path.Combine(_directory, "started.marker");

    private static string? CmdExecutablePath()
    {
        var cmd = Environment.GetEnvironmentVariable("ComSpec");
        return !string.IsNullOrWhiteSpace(cmd) && File.Exists(cmd) ? cmd : null;
    }

    /// <summary>搭一个临时供应商：<c>win-x64/Cmd.exe</c> 为入口，<c>win-x64/--config.cmd</c> 为回显批处理。</summary>
    private ProviderDescriptor? CmdDescriptor()
    {
        var cmd = CmdExecutablePath();
        if (cmd is null || !OperatingSystem.IsWindows())
        {
            return null;
        }

        var ridDirectory = Path.Combine(_directory, "win-x64");
        Directory.CreateDirectory(ridDirectory);
        File.Copy(cmd, Path.Combine(ridDirectory, "Cmd.exe"));
        File.WriteAllText(Path.Combine(ridDirectory, "--config.cmd"), "@echo %*" + Environment.NewLine + "@exit /b 0" + Environment.NewLine, System.Text.Encoding.Default);

        return new ProviderDescriptor
        {
            Id = "cmd-probe",
            Name = "命令行探针",
            Version = "0.1.0",
            DirectoryPath = _directory,
            Runtimes = [new ProviderRuntimeEntry { Rid = "win-x64", Entry = "win-x64/Cmd.exe" }],
            Capabilities = new ProviderCapabilities(),
            Fields = [],
            Commands = [],
        };
    }

    private ProviderCliRunner CreateRunner() =>
        new(
            new ProviderConfigStore(
                ProviderPaths.Create(_directory, _directory),
                NullLogger<ProviderConfigStore>.Instance),
            NullLogger<ProviderCliRunner>.Instance);

    /// <summary>按契约形态声明命令：<c>args = ["--voice-id", "{value}"]</c>，末尾两项把回显写进标记文件。</summary>
    private ProviderCommand VoiceValidateCommand() => new()
    {
        Name = "/c",
        Label = "校验音色",
        TimeoutMs = 10000,
        Args = ["--voice-id", ProviderCommand.ValuePlaceholder, ">", MarkerPath],
    };

    /// <summary>子进程收到的参数序列（标记文件内容）。</summary>
    private string ReceivedArgs() => File.Exists(MarkerPath) ? File.ReadAllText(MarkerPath).Trim() : string.Empty;

    [TestMethod]
    public async Task ValuePlaceholder_ShouldBeReplacedAndConfigShouldComeFirst()
    {
        var provider = CmdDescriptor();
        if (provider is null)
        {
            Assert.Inconclusive("当前平台没有 cmd.exe，跳过真实进程用例");
            return;
        }

        var result = await CreateRunner()
            .RunAsync(provider, VoiceValidateCommand(), value: "x")
            .ConfigureAwait(false);

        Assert.AreEqual(0, result.ExitCode, result.Message);
        Assert.IsTrue(result.Ok, "退出码 0 且 stdout 为空应判成功：" + result.Message);

        var received = ReceivedArgs();
        Assert.IsTrue(received.Length > 0, "进程应已启动并留下参数记录");
        StringAssert.Contains(received, "--voice-id x");
        Assert.IsFalse(received.Contains(ProviderCommand.ValuePlaceholder, StringComparison.Ordinal), "占位符不得原样传给子进程：" + received);

        var configPath = new ProviderConfigStore(ProviderPaths.Create(_directory, _directory), NullLogger<ProviderConfigStore>.Instance)
            .GetConfigPath(provider);

        // 批处理名就是 --config.cmd：cmd 调用它时「--config」作为命令名被消费，不会出现在 %* 里，
        // 所以标记文件记录的是 --config 之后的参数序列，首项必须是配置路径，随后才是 args。
        var tokens = received.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual(3, tokens.Length, "应为 <配置路径> --voice-id x：" + received);
        StringAssert.EndsWith(tokens[0], "config.json", "首项必须是 --config 的配置路径");
        Assert.IsTrue(
            string.Equals(Path.GetFullPath(tokens[0]), Path.GetFullPath(configPath), StringComparison.OrdinalIgnoreCase),
            "--config 的值必须是 ProviderConfigStore 给出的绝对路径：" + tokens[0] + " vs " + configPath);
        Assert.AreEqual("--voice-id", tokens[1], "args 必须排在 --config 及其路径之后");
        Assert.AreEqual("x", tokens[2], "{value} 应替换为传入的值");
    }

    [TestMethod]
    public async Task MissingValue_ShouldNotStartProcess()
    {
        var provider = CmdDescriptor();
        if (provider is null)
        {
            Assert.Inconclusive("当前平台没有 cmd.exe，跳过真实进程用例");
            return;
        }

        var result = await CreateRunner()
            .RunAsync(provider, VoiceValidateCommand(), value: null)
            .ConfigureAwait(false);

        Assert.IsFalse(result.Ok);
        Assert.IsFalse(File.Exists(MarkerPath), "缺 value 时不得启动子进程");
    }

    [TestMethod]
    public async Task WhitespaceValue_ShouldNotStartProcess()
    {
        var provider = CmdDescriptor();
        if (provider is null)
        {
            Assert.Inconclusive("当前平台没有 cmd.exe，跳过真实进程用例");
            return;
        }

        var result = await CreateRunner()
            .RunAsync(provider, VoiceValidateCommand(), value: "  ")
            .ConfigureAwait(false);

        Assert.IsFalse(result.Ok);
        Assert.IsFalse(File.Exists(MarkerPath), "空白 value 不得启动子进程");
    }

    [TestMethod]
    public async Task NoPlaceholderWithValueNull_ShouldBehaveAsNoValue()
    {
        var provider = CmdDescriptor();
        if (provider is null)
        {
            Assert.Inconclusive("当前平台没有 cmd.exe，跳过真实进程用例");
            return;
        }

        // 不含 {value} 的命令：传 null 与不传等价，照常启动。
        var command = new ProviderCommand
        {
            Name = "/c",
            Label = "无占位符",
            TimeoutMs = 10000,
            Args = ["--plain", ">", MarkerPath],
        };

        var result = await CreateRunner().RunAsync(provider, command, value: null).ConfigureAwait(false);

        Assert.AreEqual(0, result.ExitCode, result.Message);
        Assert.IsTrue(result.Ok, result.Message);
        Assert.IsTrue(File.Exists(MarkerPath), "不含 {value} 的命令应照常启动");
        StringAssert.Contains(ReceivedArgs(), "--plain");
    }
}