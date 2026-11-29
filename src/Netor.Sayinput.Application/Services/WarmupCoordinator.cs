using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Services;

/// <summary>
/// 预热单飞。重复 Begin 不重置计时；超过 180 秒的旧任务作废（04 §3.7）。
/// </summary>
public sealed class WarmupCoordinator
{
    private readonly IAsrEngine _asr;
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
    {
        _asr = asr;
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

            if (_asr.State == EngineState.Ready && _running is null or { IsCompletedSuccessfully: true })
            {
                return true;
            }

            task = _running;
        }

        if (task is null)
        {
            return _asr.State == EngineState.Ready;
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
            await _asr.WarmupAsync(CancellationToken.None).ConfigureAwait(false);
            var elapsed = (DateTimeOffset.UtcNow - startedAt).TotalSeconds;
            lock (_gate)
            {
                if (token != _token)
                {
                    return false;
                }

                _estimateSeconds = Math.Clamp((_estimateSeconds * 0.7) + (elapsed * 0.3), MinEstimate, MaxEstimate);
                _running = null;
                return _asr.State == EngineState.Ready;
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
}
