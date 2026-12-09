using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// 按 05 §6 调用子进程一次性命令：<c>&lt;entry&gt; &lt;command&gt; --config &lt;abs&gt; [args...]</c>。
/// <c>args</c> 逐项加入 <c>ArgumentList</c>，整项为 <c>{value}</c> 的项替换为调用方传入的值，其余原样；不做 shell 拼接、拆分或转义。
/// </summary>
public sealed partial class ProviderCliRunner : IProviderCliRunner
{
    private const int MaxStdoutBytes = 64 * 1024;
    private const int MaxStderrBytes = 1024 * 1024;
    private const int TruncatedPreviewBytes = 1024;

    /// <summary>候选值协议：<c>data.choices</c>（05 §6.3）。</summary>
    private const string ChoicesKey = "choices";

    private readonly IProviderConfigStore _configStore;
    private readonly ILogger<ProviderCliRunner> _logger;

    public ProviderCliRunner(IProviderConfigStore configStore, ILogger<ProviderCliRunner> logger)
    {
        _configStore = configStore;
        _logger = logger;
    }

    /// <summary>
    /// 执行命令。超时按 <c>timeoutMs</c> 终止整棵进程树且不重试。
    /// 命令含 <c>{value}</c> 而 <paramref name="value"/> 为 null 或空白时不启动进程，直接返回失败结果。
    /// </summary>
    public async Task<ProviderCommandResult> RunAsync(
        ProviderDescriptor provider,
        ProviderCommand command,
        string? value = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(command);

        var rid = ProviderRuntimeId.Current;
        var entryPath = rid is null ? null : provider.ResolveEntryPath(rid);

        if (entryPath is null || !File.Exists(entryPath))
        {
            return new ProviderCommandResult
            {
                Ok = false,
                ExitCode = -1,
                Message = "缺少当前平台的可执行文件",
            };
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = entryPath,
            WorkingDirectory = Path.GetDirectoryName(entryPath) ?? provider.DirectoryPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
        };

        startInfo.ArgumentList.Add(command.Name);
        startInfo.ArgumentList.Add("--config");
        startInfo.ArgumentList.Add(_configStore.GetConfigPath(provider));

        if (string.IsNullOrWhiteSpace(value))
        {
            var needsValue = false;
            foreach (var arg in command.Args)
            {
                if (string.Equals(arg, ProviderCommand.ValuePlaceholder, StringComparison.Ordinal))
                {
                    needsValue = true;
                    break;
                }
            }

            if (needsValue)
            {
                return new ProviderCommandResult
                {
                    Ok = false,
                    ExitCode = -1,
                    Message = $"命令 {command.Name} 缺少命令参数（{ProviderCommand.ValuePlaceholder}），未执行",
                };
            }
        }

        foreach (var arg in command.Args)
        {
            startInfo.ArgumentList.Add(
                string.Equals(arg, ProviderCommand.ValuePlaceholder, StringComparison.Ordinal) ? value! : arg);
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            return new ProviderCommandResult
            {
                Ok = false,
                ExitCode = -1,
                Message = "子进程未能启动",
            };
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(command.TimeoutMs));

        var stdoutTask = ReadLimitedAsync(process.StandardOutput, MaxStdoutBytes);
        var stderrTask = ReadStderrAsync(process.StandardError, command, progress);

        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            var timedOut = !cancellationToken.IsCancellationRequested;

            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // 已退出。
                }
            }

            return new ProviderCommandResult
            {
                Ok = false,
                ExitCode = -1,
                Message = timedOut ? $"命令超时（{command.TimeoutMs} ms）" : "命令已取消",
                TimedOut = timedOut,
            };
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderrResult = await stderrTask.ConfigureAwait(false);

        if (stderrResult.Overflowed)
        {
            _logger.LogWarning("供应商 {Id} 命令 {Name} 的 stderr 超过 1 MiB，已截断", provider.Id, command.Name);
        }

        return BuildResult(command, process.ExitCode, stdout, stderrResult.LastProgress);
    }


    /// <summary>读取 stdout，限长 64 KiB；超限后继续读但丢弃（05 §6.3 第 2 条）。</summary>
    private static async Task<string> ReadLimitedAsync(StreamReader reader, int limit)
    {
        var builder = new StringBuilder();
        var buffer = new char[4096];

        while (true)
        {
            var read = await reader.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0)
            {
                return builder.ToString();
            }

            var remaining = limit - builder.Length;
            if (remaining <= 0)
            {
                continue;
            }

            builder.Append(buffer, 0, Math.Min(read, remaining));
        }
    }

    /// <summary>逐行读 stderr：解析进度行、其余脱敏后进日志；累计上限 1 MiB。</summary>
    private async Task<(bool Overflowed, int? LastProgress)> ReadStderrAsync(
        StreamReader reader,
        ProviderCommand command,
        IProgress<int>? progress)
    {
        var bytes = 0;
        var overflowed = false;
        int? lastProgress = null;

        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            bytes += line.Length;
            if (bytes > MaxStderrBytes)
            {
                overflowed = true;
                continue;
            }

            if (command.ProgressViaStderr && TryParseProgress(line, out var percent, out var text))
            {
                lastProgress = percent;
                progress?.Report(percent);
                _logger.LogInformation("供应商命令进度 {Percent}%：{Text}", percent, StderrRedactor.Redact(text));
                continue;
            }

            _logger.LogDebug("供应商命令 stderr: {Line}", StderrRedactor.Redact(line));
        }

        return (overflowed, lastProgress);
    }
}
