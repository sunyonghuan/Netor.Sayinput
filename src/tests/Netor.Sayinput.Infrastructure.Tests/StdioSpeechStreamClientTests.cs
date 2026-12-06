using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// <c>StdioSpeechStreamClient</c>（执行单 S6、03 全篇）。用已 AOT 发布的 echo 做真实子进程集成验证：
/// 完整会话、ready 状态、断管后退避重启。未发布 <c>speechs/echo/&lt;rid&gt;/Echo</c> 时 Inconclusive。
/// </summary>
[TestClass]
public sealed class StdioSpeechStreamClientTests
{
    private string _directory = string.Empty;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sayinput-stream-" + Guid.NewGuid().ToString("N"));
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

    /// <summary>仓库根：解决方案位于 <c>&lt;repo&gt;/src/</c>。</summary>
    private static string RepoRoot()
    {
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

    private static string? EchoProviderDirectory()
    {
        var rid = ProviderRuntimeId.Current;
        if (rid is null)
        {
            return null;
        }

        var exeName = EchoExecutableName(rid);
        var root = Path.Combine(RepoRoot(), "speechs", "echo");
        return File.Exists(Path.Combine(root, rid, exeName)) ? root : null;
    }

    /// <summary>echo 的可执行体名：provider id 的段名（05 §3.2），Windows 加 .exe。</summary>
    private static string EchoExecutableName(string rid) =>
        rid.StartsWith("win", StringComparison.Ordinal) ? "Echo.exe" : "Echo";

    private static ProviderDescriptor EchoDescriptor(string directoryPath)
    {
        var rid = ProviderRuntimeId.Current!;
        var exeName = EchoExecutableName(rid);
        return new ProviderDescriptor
        {
            Id = "echo",
            Name = "回声供应商",
            Version = "0.1.0",
            DirectoryPath = directoryPath,
            Runtimes = [new ProviderRuntimeEntry { Rid = rid, Entry = rid + "/" + exeName }],
            Capabilities = new ProviderCapabilities(),
            Fields = [],
        };
    }

    private StdioSpeechStreamClient CreateClient() =>
        new(
            new ProviderConfigStore(
                ProviderPaths.Create(_directory, _directory),
                NullLogger<ProviderConfigStore>.Instance),
            NullLogger<StdioSpeechStreamClient>.Instance);

    /// <summary>把定长音频切成 1280 字节一帧，模拟 VAD 切句后的上送。</summary>
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> AudioAsync(
        int chunks,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < chunks; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new byte[SpeechFrameAudioChunkBytes];
            await Task.Yield();
        }
    }

    /// <summary>与 <c>SpeechFrameType.AudioChunkBytes</c> 一致；测试工程不引用内部常量时也保持一致。</summary>
    private const int SpeechFrameAudioChunkBytes = 1280;

    [TestMethod]
    public async Task 完整会话返回Partial与Final与Closed()
    {
        var directory = EchoProviderDirectory();
        if (directory is null)
        {
            Assert.Inconclusive("未发布 speechs/echo/<rid>/Echo，跳过真实子进程集成用例（执行单 S5 产物缺失）");
            return;
        }

        await using var client = CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await client.StartAsync(EchoDescriptor(directory), timeout.Token).ConfigureAwait(false);
        Assert.AreEqual(ProcessState.Ready, client.State, "SessionStart 前子进程应已 ready");

        var events = new List<SpeechStreamEvent>();
        var options = new SpeechSessionOptions { SessionId = "00000000000000cd", Language = "zh" };

        await foreach (var evt in client.StreamAsync(options, AudioAsync(25), timeout.Token).ConfigureAwait(false))
        {
            events.Add(evt);
        }

        Assert.IsTrue(events.Count >= 3, "至少应有 Partial、Final、Closed 三个事件，实际 " + events.Count);

        var partial = events.OfType<SpeechStreamEvent.Partial>().FirstOrDefault();
        Assert.IsNotNull(partial, "应先有 Partial");
        Assert.AreEqual("echo 25 frames / 32000 bytes", partial.Text, "帧数与字节数必须与上行一致（无错位、无丢帧）");

        var final = events.OfType<SpeechStreamEvent.Final>().FirstOrDefault();
        Assert.IsNotNull(final, "SessionEnd 后应有 Final");
        Assert.AreEqual(partial.Text, final.Text, "Final 必须覆盖此前 Partial 的文本");

        var closed = events.OfType<SpeechStreamEvent.Closed>().LastOrDefault();
        Assert.IsNotNull(closed, "会话终帧必须是 Closed");
        Assert.AreEqual("completed", closed.Reason);
        Assert.AreEqual(25, closed.AudioChunks);
        Assert.AreEqual(0, closed.AudioDropped);
        Assert.AreEqual(events[^1], closed, "Closed 必须是最后一个事件");
    }

    /// <summary>
    /// 连续三次会话都必须拿到事件与 Closed。曾经的 bug：读循环收到第一个会话的 <c>Closed</c> 就 return，
    /// <c>finally</c> 顺手 <c>TryComplete()</c> 关掉常驻下行通道；第二次会话的
    /// <c>WaitToReadAsync</c> 立即返回 false，一个事件都拿不到，转写被当成空结果丢掉。
    /// 用户感受就是「第一句能听出来，之后每句都说没听清」。
    /// </summary>
    [TestMethod]
    public async Task 连续会话每句都能拿到Closed()
    {
        var directory = EchoProviderDirectory();
        if (directory is null)
        {
            Assert.Inconclusive("未发布 speechs/echo/<rid>/Echo，跳过真实子进程集成用例（执行单 S5 产物缺失）");
            return;
        }

        await using var client = CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await client.StartAsync(EchoDescriptor(directory), timeout.Token).ConfigureAwait(false);

        for (var round = 1; round <= 3; round++)
        {
            var events = new List<SpeechStreamEvent>();
            var options = new SpeechSessionOptions
            {
                SessionId = "00000000000000" + round.ToString("x2"),
                Language = "zh",
            };

            await foreach (var evt in client.StreamAsync(options, AudioAsync(5), timeout.Token).ConfigureAwait(false))
            {
                events.Add(evt);
            }

            Assert.IsTrue(
                events.Count > 0,
                $"第 {round} 次会话一个事件都没收到：常驻下行通道被上一会话的 Closed 关掉了");
            Assert.IsNotNull(
                events.OfType<SpeechStreamEvent.Closed>().LastOrDefault(),
                $"第 {round} 次会话必须收到 Closed 终帧");
        }
    }


    [TestMethod]
    public async Task 入口缺失时启动抛可见异常()
    {
        await using var client = CreateClient();
        var provider = EchoDescriptor(Path.Combine(_directory, "missing"));

        var ex = await Assert.ThrowsExactlyAsync<SpeechStreamStartException>(
            () => client.StartAsync(provider, CancellationToken.None)).ConfigureAwait(false);

        StringAssert.Contains(ex.Message, "echo", "异常应带供应商 id 便于定位");
    }

    [TestMethod]
    public async Task 未启动时开会话抛异常()
    {
        await using var client = CreateClient();

        var ex = await Assert.ThrowsExactlyAsync<SpeechStreamStartException>(
            async () =>
            {
                await foreach (var _ in client.StreamAsync(
                    new SpeechSessionOptions(),
                    AudioAsync(1),
                    CancellationToken.None).ConfigureAwait(false))
                {
                }
            }).ConfigureAwait(false);

        StringAssert.Contains(ex.Message, "尚未启动");
    }

    [TestMethod]
    public async Task 子进程被kill后按退避重启恢复ready()
    {
        var directory = EchoProviderDirectory();
        if (directory is null)
        {
            Assert.Inconclusive("未发布 speechs/echo/<rid>/Echo，跳过真实子进程集成用例（执行单 S5 产物缺失）");
            return;
        }

        await using var client = CreateClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await client.StartAsync(EchoDescriptor(directory), timeout.Token).ConfigureAwait(false);
        Assert.AreEqual(ProcessState.Ready, client.State);

        // 直接杀掉子进程：模拟崩溃（不重放音频、不重试副作用）。
        var killed = KillChild(client);
        Assert.IsTrue(killed, "应能定位并终止 echo 子进程");

        var restarted = await client.TryRestartAsync(timeout.Token).ConfigureAwait(false);

        Assert.IsTrue(restarted, "退避重启应在 5 次内成功");
        Assert.AreEqual(ProcessState.Ready, client.State, "重启后应重新回到 ready");
    }

    /// <summary>找出 client 拉起的 echo 子进程并 Kill。窗口期短，失败即判测试失败而非跳过。</summary>
    private static bool KillChild(StdioSpeechStreamClient client)
    {
        _ = client;
        var processes = System.Diagnostics.Process.GetProcessesByName("Echo");
        try
        {
            foreach (var process in processes)
            {
                // 只杀本仓库发布目录下的 echo 子进程，避免误伤其它 provider。
                var path = TryGetPath(process);
                if (path is null || !path.Contains("speechs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
                return true;
            }

            return false;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static string? TryGetPath(System.Diagnostics.Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
