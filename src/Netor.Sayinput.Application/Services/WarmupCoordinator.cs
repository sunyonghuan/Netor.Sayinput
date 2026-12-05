using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Services;

/// <summary>
/// 预热单飞。重复 Begin 不重置计时；超过 180 秒的旧任务作废（04 §3.7）。
/// </summary>
/// <remarks>
/// 转写与整理各有独立的预热入口，这里必须两边都叫：<c>IAsrEngine</c> 走线上或供应商时，
/// 它自己的预热完全不碰本地宿主；只问 ASR 会让「线上转写 + 本地整理」这一挡永久整理不了。
/// 两个引擎共用同一个进程内宿主时，重复的 LoadAsync 由宿主幂等合并，不会加载两次。
/// </remarks>
public sealed class WarmupCoordinator
{
    private readonly IAsrEngine _asr;
    private readonly IPolishEngine? _polish;
    private readonly ILogger<WarmupCoordinator>? _logger;
    private readonly object _gate = new();
    private long _token;
    private DateTimeOffset? _startedAt;
    private double _estimateSeconds = 12;
    private Task<bool>? _running;
    private const double MinEstimate = 3;
    private const double MaxEstimate = 30;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(180);

    public WarmupCoordinator(IAsrEngine asr, ILogger<WarmupCoordinator>? logger = null)
        : this(asr, polish: null, logger)
    {
    }

    public WarmupCoordinator(IAsrEngine asr, IPolishEngine? polish, ILogger<WarmupCoordinator>? logger = null)
    {
        _asr = asr;
        _polish = polish;
        _logger = logger;
    }

    public bool IsWarming
    {
        get
        {
            lock (_gate)
            {
                return _running is { IsCompleted: false };
            }
        }
    }

    /// <summary>
    /// 预热完成只看转写：整理预热失败时转写仍然可用，让用户先能说话。
    /// 整理没起来会在真正整理时按既有路径提示「整理失败，已保留原文」。
    /// </summary>
    private bool IsReady => _asr.State == EngineState.Ready;

    public (long Token, bool IsNew) Begin()
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (_running is { IsCompleted: false } && _startedAt is not null && now - _startedAt < StaleAfter)
            {
                return (_token, false);
            }

            _token++;
            _startedAt = now;
            var token = _token;
            _running = LoadAsync(token, now);
            return (token, true);
        }
    }

    public int GetRemainingSeconds()
    {
        lock (_gate)
        {
            if (_running is not { IsCompleted: false } || _startedAt is null)
            {
                return 0;
            }

            var elapsed = (DateTimeOffset.UtcNow - _startedAt.Value).TotalSeconds;
            var left = _estimateSeconds - elapsed;
            return left <= 0 ? 0 : (int)Math.Ceiling(left);
        }
    }

    public async Task<bool> WaitAsync(long token, CancellationToken ct)
    {
        Task<bool>? task;
        lock (_gate)
        {
            if (token != _token)
            {
                return false;
            }

            if (IsReady && _running is null or { IsCompletedSuccessfully: true })
            {
                return true;
            }

            task = _running;
        }

        if (task is null)
        {
            return IsReady;
        }

        var completed = await Task.WhenAny(task, Task.Delay(Timeout.Infinite, ct)).ConfigureAwait(false);
        if (completed != task)
        {
            throw new OperationCanceledException(ct);
        }

        var ok = await task.ConfigureAwait(false);
        lock (_gate)
        {
            return ok && token == _token;
        }
    }

    private async Task<bool> LoadAsync(long token, DateTimeOffset startedAt)
    {
        try
        {
            // 先转写后整理：转写是用户按键后立刻要用的，整理晚一步不影响。
            await _asr.WarmupAsync(CancellationToken.None).ConfigureAwait(false);
            await WarmupPolishAsync().ConfigureAwait(false);
            var elapsed = (DateTimeOffset.UtcNow - startedAt).TotalSeconds;
            lock (_gate)
            {
                if (token != _token)
                {
                    return false;
                }

                _estimateSeconds = Math.Clamp((_estimateSeconds * 0.7) + (elapsed * 0.3), MinEstimate, MaxEstimate);
                _running = null;
                return IsReady;
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (token == _token)
                {
                    _running = null;
                }
            }

            _logger?.LogError(ex, "ASR 预热失败。");
            return false;
        }
    }

    /// <summary>
    /// 预热整理引擎。失败只记日志、不把整次预热判死：
    /// 转写能用就先让用户说话，整理失败时面板会按既有路径提示「整理失败，已保留原文」。
    /// </summary>
    private async Task WarmupPolishAsync()
    {
        if (_polish is null)
        {
            return;
        }

        try
        {
            await _polish.WarmupAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "整理引擎预热失败，转写不受影响。");
        }
    }
}
