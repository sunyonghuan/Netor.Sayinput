using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// 一个被主进程托管的适配子进程实例（03 §2）。负责启动、帧读写、stderr 收集与清理。
/// 不做重启决策——退避重启由上层按 <see cref="ProcessState"/> 判断。
/// 帧协议细节见 <c>ManagedProcess.Frames.cs</c>（拆分以控制单文件长度，AT-07）。
/// </summary>
internal sealed partial class ManagedProcess : IAsyncDisposable
{
    private const int MaxStderrBytes = 1024 * 1024;

    /// <summary>保留最近多少行 stderr，供失败时一次性提升为 Warning。</summary>
    private const int RecentStderrLimit = 20;

    /// <summary>最近 stderr 行。只在失败时输出，避免正常帧日志被刷屏。</summary>
    private readonly Queue<string> _recentStderr = new();
    private readonly object _stderrGate = new();

    private readonly ProviderDescriptor _provider;
    private readonly ILogger _logger;
    private readonly Stream _stdin;
    private readonly Stream _stdout;
    private readonly Task _stderrPump;

    /// <summary>
    /// 常驻下行通道：读循环是唯一写者，会话消费是唯一读者。
    /// 常驻而非每会话新建，是因为子进程启动即先发 <c>ProcessState</c>，该帧早于任何会话（03 §5.1）。
    /// </summary>
    private readonly Channel<SpeechStreamEvent> _downstream = Channel.CreateUnbounded<SpeechStreamEvent>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _readLoop;

    private int _stderrBytes;
    private bool _stderrOverflowLogged;

    public ManagedProcess(
        ProviderDescriptor provider,
        ILogger logger,
        Process process,
        Stream stdin,
        Stream stdout)
    {
        _provider = provider;
        _logger = logger;
        Process = process;
        _stdin = stdin;
        _stdout = stdout;
        _stderrPump = PumpStderrAsync(process.StandardError);
        _readLoop = ReadLoopAsync(_downstream.Writer, CancellationToken.None);
    }

    public Process Process { get; }

    /// <summary>下行事件流；会话以 <c>Closed</c> 结束，但通道持续存活到进程退出。</summary>
    public ChannelReader<SpeechStreamEvent> Reader => _downstream.Reader;

    /// <summary>当前会话 id；仅用于补全缺 <c>sessionId</c> 的 <c>Closed</c> 载荷。</summary>
    public string? CurrentSessionId { get; set; }

    public ProcessState State { get; private set; } = ProcessState.Warming;

    public string? StatusMessage { get; private set; }

    /// <summary>标记为失败并固定原因，供设置页直接展示（05 §8 末段）。</summary>
    public void MarkFailed(string reason)
    {
        State = ProcessState.Failed;
        StatusMessage = reason;
        _ready.TrySetException(new SpeechStreamStartException(reason));
    }

    /// <summary>标记为重启中并给出进度说明。</summary>
    public void MarkRestarting(string reason)
    {
        State = ProcessState.Restarting;
        StatusMessage = reason;
    }

    /// <summary>
    /// 等待子进程自报 <c>ProcessState(ready)</c>（03 §5.1、§7 硬性规则 4：未收到 ready 前不得发 SessionStart）。
    /// 读到 <c>unavailable</c>、通道提前关闭或超时均抛 <see cref="SpeechStreamStartException"/>。
    /// </summary>
    public async Task WaitForReadyAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = Task.Delay(timeout, timeoutSource.Token);
        var finished = await Task.WhenAny(_ready.Task, _readLoop, delay).ConfigureAwait(false);

        if (finished == _ready.Task)
        {
            await _ready.Task.ConfigureAwait(false);
            await timeoutSource.CancelAsync().ConfigureAwait(false);
            return;
        }

        await timeoutSource.CancelAsync().ConfigureAwait(false);

        if (finished == delay)
        {
            throw new SpeechStreamStartException(
                "供应商 " + _provider.Id + " 等待就绪超时（" + timeout.TotalSeconds + " s）");
        }

        throw new SpeechStreamStartException(
            "供应商 " + _provider.Id + " 在就绪前退出：" + (StatusMessage ?? "子进程通道已关闭"));
    }

    /// <summary>启动子进程：<c>&lt;entry&gt; serve --config &lt;abs&gt;</c>，工作目录为 entry 所在目录。</summary>
    public static ManagedProcess Start(
        ProviderDescriptor provider,
        string entryPath,
        string configPath,
        ILogger logger)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = entryPath,
            WorkingDirectory = Path.GetDirectoryName(entryPath) ?? provider.DirectoryPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        startInfo.ArgumentList.Add("serve");
        startInfo.ArgumentList.Add("--config");
        startInfo.ArgumentList.Add(configPath);

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
        {
            throw new SpeechStreamStartException($"供应商 {provider.Id} 子进程未能启动");
        }

        process.StandardInput.AutoFlush = true;

        return new ManagedProcess(
            provider,
            logger,
            process,
            process.StandardInput.BaseStream,
            process.StandardOutput.BaseStream);
    }

    /// <summary>会话结束后等待读写循环收尾；不无限等，超时直接返回交由上层停止。</summary>
    public async Task TryFinishSessionAsync(Task reader, Task writer)
    {
        var all = Task.WhenAll(reader, writer);
        var finished = await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);

        if (finished != all)
        {
            _logger.LogDebug("供应商 {Id} 会话循环未在 2s 内结束", _provider.Id);
        }
    }

    /// <summary>stderr 逐行收集并脱敏后写日志；单进程累计上限 1 MiB，超出后继续读取但丢弃。</summary>
    private async Task PumpStderrAsync(StreamReader reader)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                _stderrBytes += line.Length;

                if (_stderrBytes > MaxStderrBytes)
                {
                    if (!_stderrOverflowLogged)
                    {
                        _stderrOverflowLogged = true;
                        _logger.LogWarning("供应商 {Id} stderr 超过 1 MiB，后续丢弃", _provider.Id);
                    }

                    continue;
                }

                var redacted = StderrRedactor.Redact(line);
                RememberStderr(redacted);
                _logger.LogDebug("供应商 {Id} stderr: {Line}", _provider.Id, redacted);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // 进程结束时的正常中断。
        }
    }
    /// <summary>记住最近若干行 stderr（已脱敏），失败时一次性输出。</summary>
    private void RememberStderr(string line)
    {
        lock (_stderrGate)
        {
            _recentStderr.Enqueue(line);
            while (_recentStderr.Count > RecentStderrLimit)
            {
                _recentStderr.Dequeue();
            }
        }
    }

    /// <summary>
    /// 会话失败时把最近的子进程 stderr 提到 Warning：用户看到的面板提示只有一句
    /// 「语音服务已断开」，真正的根因（模型不兼容、鉴权失败、帧协议不符）全在子进程 stderr 里。
    /// Debug 级别默认不写入日志文件，等于现场没有证据。
    /// </summary>
    public void LogRecentStderr(string? reason = null)
    {
        string[] lines;
        lock (_stderrGate)
        {
            if (_recentStderr.Count == 0)
            {
                return;
            }

            lines = _recentStderr.ToArray();
        }

        _logger.LogWarning(
            "供应商 {Id} 最近 {Count} 行 stderr（原因：{Reason}）：\n{Detail}",
            _provider.Id,
            lines.Length,
            reason ?? "会话失败",
            string.Join('\n', lines));
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!Process.HasExited)
            {
                // 先关 stdin 表示不再有输入（03 §2），给子进程自然结束的机会。
                try
                {
                    _stdin.Close();
                }
                catch (IOException)
                {
                    // 已关闭。
                }

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await Process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    _logger.LogWarning("供应商 {Id} 未在 2s 内退出，强制终止", _provider.Id);
                    Process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (InvalidOperationException)
        {
            // 进程早已析构。
        }
        finally
        {
            try
            {
                await _stderrPump.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // 忽略收尾异常。
            }

            Process.Dispose();
        }
    }
}
