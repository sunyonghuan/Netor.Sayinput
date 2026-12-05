using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// 供应商适配子进程的 stdio 客户端（03 全篇）。只搬帧，不理解任何供应商协议。
/// 下行 256 帧有界不丢；上行音频可丢（02 §9 D5），由调用方限流。
/// </summary>
public sealed class StdioSpeechStreamClient : ISpeechStreamClient
{
    private const int DownstreamCapacity = 256;
    private const int RestartBackoffMs = 200;
    private const int MaxConsecutiveRestarts = 5;

    /// <summary>等待 <c>ProcessState(ready)</c> 的上限；超时按启动失败处理，不阻塞界面（02 §2.4）。</summary>
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);
    private readonly IProviderConfigStore _configStore;
    private readonly ILogger<StdioSpeechStreamClient> _logger;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);

    private ManagedProcess? _process;
    private ProviderDescriptor? _provider;

    public StdioSpeechStreamClient(IProviderConfigStore configStore, ILogger<StdioSpeechStreamClient> logger)
    {
        _configStore = configStore;
        _logger = logger;
    }

    public ProcessState State => _process?.State ?? ProcessState.Stopped;

    public string? StatusMessage => _process?.StatusMessage;

    /// <summary>启动子进程并等到 <c>ProcessState(ready)</c>。不做进程内探测，只看子进程自报（03 §5.1）。</summary>
    public async Task StartAsync(ProviderDescriptor provider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider);

        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_process is { State: ProcessState.Ready })
            {
                return;
            }

            await StopCoreAsync().ConfigureAwait(false);

            var rid = ProviderRuntimeId.Current
                ?? throw new SpeechStreamStartException("无法判定当前平台 RID");

            var entryPath = provider.ResolveEntryPath(rid);
            if (entryPath is null || !File.Exists(entryPath))
            {
                _process?.MarkFailed("缺少当前 RID 的可执行文件");
                throw new SpeechStreamStartException("供应商 " + provider.Id + " 缺少当前 RID 的可执行文件");
            }

            _provider = provider;

            try
            {
                _process = ManagedProcess.Start(
                    provider,
                    entryPath,
                    _configStore.GetConfigPath(provider),
                    _logger);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new SpeechStreamStartException(
                    "供应商 " + provider.Id + " 子进程启动失败：" + ex.Message, ex);
            }

            // 03 §5.1 / §7 规则 4：未收到 ProcessState(ready) 前不得发送 SessionStart。
            await _process.WaitForReadyAsync(StartupTimeout, cancellationToken).ConfigureAwait(false);

            _logger.LogInformation("供应商 {Id} 子进程已就绪：{Entry}", provider.Id, entryPath);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async IAsyncEnumerable<SpeechStreamEvent> StreamAsync(
        SpeechSessionOptions options,
        IAsyncEnumerable<ReadOnlyMemory<byte>> audio,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(audio);

        var process = _process ?? throw new SpeechStreamStartException("子进程尚未启动");

        if (process.State is not (ProcessState.Ready or ProcessState.Warming))
        {
            throw new SpeechStreamStartException($"子进程状态为 {process.State}，无法开始会话");
        }

        var sessionId = options.SessionId ?? Guid.NewGuid().ToString("n");

        // 清掉上一会话残留的事件再切会话 id：上一次可能因取消提前 yield break，
        // 通道里还躺着它的 Partial/Closed，不清就会把这次会话直接截成空结果。
        while (process.Reader.TryRead(out _))
        {
        }

        process.CurrentSessionId = sessionId;

        // 先启上行写入（含 SessionStart），再按顺序从常驻下行通道取本会话事件；
        // 读到 Closed 即结束**本会话**，但绝不关闭常驻通道——子进程还要服务下一句。
        var writer = process.WriteLoopAsync(options, sessionId, audio, cancellationToken);

        try
        {
            while (await process.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!process.Reader.TryRead(out var evt))
                {
                    continue;
                }

                // 失败时必须落盘子进程 stderr：主进程只能拿到一句面向用户的短句，
                // 而根因（模型不兼容、鉴权、协议不符）只在子进程 stderr 里，且它是 Debug 级不写文件。
                if (evt is SpeechStreamEvent.Failed)
                {
                    process.LogRecentStderr("会话失败帧");
                }

                yield return evt;

                if (evt is SpeechStreamEvent.Closed)
                {
                    yield break;
                }
            }
        }
        finally
        {
            await process.TryFinishSessionAsync(Task.CompletedTask, writer).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 崩溃后按指数退避重启（0.2/0.4/0.8/1.6/3.2 s，上限 5 s，最多 5 次）。
    /// **不重放音频、不重试未完成副作用**（02 §9 D3、D12）。
    /// </summary>
    public async Task<bool> TryRestartAsync(CancellationToken cancellationToken)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_provider is null || _process is null)
            {
                return false;
            }

            for (var attempt = 1; attempt <= MaxConsecutiveRestarts; attempt++)
            {
                var delay = Math.Min(RestartBackoffMs * (1 << (attempt - 1)), 5000);
                _process.MarkRestarting($"第 {attempt} 次重启，{delay} ms 后重试");

                try
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }

                await _process.DisposeAsync().ConfigureAwait(false);

                try
                {
                    _process = ManagedProcess.Start(
                        _provider,
                        _provider.ResolveEntryPath(ProviderRuntimeId.Current ?? string.Empty)
                            ?? throw new SpeechStreamStartException("缺少入口"),
                        _configStore.GetConfigPath(_provider),
                        _logger);

                    // 重启同样必须等到 ProcessState(ready) 才算恢复（03 §7 表格「配置保存后」行）。
                    await _process.WaitForReadyAsync(StartupTimeout, cancellationToken).ConfigureAwait(false);

                    _logger.LogInformation("供应商 {Id} 第 {Attempt} 次重启成功", _provider.Id, attempt);
                    return true;
                }
                catch (Exception ex) when (ex is SpeechStreamStartException
                    or System.ComponentModel.Win32Exception
                    or IOException)
                {
                    _logger.LogWarning(ex, "供应商 {Id} 第 {Attempt} 次重启失败", _provider.Id, attempt);
                }
            }

            _process?.MarkFailed("重启次数超过上限，供应商不可用");
            return false;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        if (_process is null)
        {
            return;
        }

        await _process.DisposeAsync().ConfigureAwait(false);
        _process = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopCoreAsync().ConfigureAwait(false);
        _lifecycle.Dispose();
    }
}
