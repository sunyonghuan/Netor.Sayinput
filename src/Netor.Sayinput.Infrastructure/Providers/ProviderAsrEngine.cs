using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// 按 manifest 声明驱动适配子进程的转写引擎（04 §4.2.1）。主进程内没有任何 providerId 分支。
/// 所选供应商不存在、不可用或启动失败时回落到进程内推理，且不清空用户的选择（05 §7.3）。
/// </summary>
public sealed class ProviderAsrEngine : IAsrEngine
{
    private const int SamplesPerChunk = SpeechFrameType.AudioChunkBytes / sizeof(short);

    private readonly IProviderRegistry _registry;
    private readonly ISpeechStreamClient _stream;
    private readonly IAsrEngine? _fallback;
    private readonly ILogger<ProviderAsrEngine> _logger;
    private readonly TimeProvider _time;

    /// <summary>回落后的首次重试间隔；随后翻倍，上限 <see cref="MaxRetryDelay"/>。</summary>
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);

    private volatile bool _usingFallback;
    private string? _fallbackReason;
    private DateTimeOffset _retryAt = DateTimeOffset.MinValue;
    private TimeSpan _retryDelay = MinRetryDelay;
    private int _disposed;

    public ProviderAsrEngine(
        IProviderRegistry registry,
        ISpeechStreamClient stream,
        ILogger<ProviderAsrEngine> logger,
        IAsrEngine? fallback = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(logger);
        _registry = registry;
        _stream = stream;
        _logger = logger;
        _fallback = fallback;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>当前是否在用进程内推理兜底。</summary>
    public bool IsUsingFallback => _usingFallback;

    /// <summary>
    /// 是否挂了进程内兜底引擎。<c>asr.allowLocalFallback</c> 关掉时为 false：
    /// 供应商不可用就只能报错，不能悄悄把本地大模型加载进显存。
    /// </summary>
    internal bool HasFallback => _fallback is not null;

    /// <summary>子进程状态优先；回落时反映兜底引擎的状态。</summary>
    public EngineState State => _usingFallback
        ? _fallback?.State ?? EngineState.Faulted
        : MapStreamState(_stream.State);

    public async Task WarmupAsync(CancellationToken ct)
    {
        ThrowIfDisposed();

        var provider = _registry.Active(ProviderSlot.Asr);

        if (provider is null)
        {
            await FallbackOrThrowAsync("未选择可用的语音供应商", ct).ConfigureAwait(false);
            return;
        }

        try
        {
            await _stream.StartAsync(provider, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SpeechStreamStartException or IOException or UnauthorizedAccessException)
        {
            await FallbackOrThrowAsync($"供应商 {provider.Id} 启动失败：{ex.Message}", ct).ConfigureAwait(false);
            return;
        }

        if (_stream.State != ProcessState.Ready)
        {
            // 子进程已拉起但未自报 ready：会话开始前会再确认，这里只记诊断。
            _logger.LogWarning(
                "供应商 {Id} 子进程已拉起但未报告 ready：{Message}",
                provider.Id,
                _stream.StatusMessage);
        }

        _usingFallback = false;
        _fallbackReason = null;
        _retryDelay = MinRetryDelay;
        _retryAt = DateTimeOffset.MinValue;
        _logger.LogInformation("供应商 {Id} 已就绪，转写走适配子进程", provider.Id);
    }

    public async Task<TranscriptionResult> TranscribeAsync(
        ReadOnlyMemory<float> samples,
        string biasContext,
        CancellationToken ct)
    {
        ThrowIfDisposed();

        if (samples.Length == 0)
        {
            throw new AsrInferenceException("没有可转写的音频。");
        }

        if (_usingFallback)
        {
            // 回落后不能永久粘在兜底引擎上：供应商恢复后用户不该重启程序才生效。
            // 到点先重试一次供应商，失败就按退避推后，避免转述时一直重拉起子进程。
            if (_time.GetUtcNow() < _retryAt)
            {
                return await TranscribeWithFallbackAsync(samples, biasContext, ct).ConfigureAwait(false);
            }

            _logger.LogInformation("转写重试供应商，上一次回落原因：{Reason}", _fallbackReason);
            await WarmupAsync(ct).ConfigureAwait(false);

            if (_usingFallback)
            {
                return await TranscribeWithFallbackAsync(samples, biasContext, ct).ConfigureAwait(false);
            }
        }

        // 未回落但子进程不在 Ready：会话前再拉一次（覆盖子进程被外部杀掉的情形）。
        if (State != EngineState.Ready)
        {
            await WarmupAsync(ct).ConfigureAwait(false);

            if (_usingFallback)
            {
                return await TranscribeWithFallbackAsync(samples, biasContext, ct).ConfigureAwait(false);
            }
        }

        var stopwatch = Stopwatch.StartNew();
        var options = new SpeechSessionOptions
        {
            Language = "zh",
            Hotwords = SplitHotwords(biasContext),
        };

        var finals = new List<string>();
        var partials = new SortedDictionary<int, string>();
        string? failure = null;

        try
        {
            await foreach (var evt in _stream.StreamAsync(options, ToPcm16Chunks(samples, ct), ct).ConfigureAwait(false))
            {
                switch (evt)
                {
                    case SpeechStreamEvent.Partial partial:
                        partials[partial.SegmentId] = partial.Text;
                        break;

                    case SpeechStreamEvent.Final final:
                        finals.Add(final.Text);
                        partials.Remove(final.SegmentId);
                        break;

                    case SpeechStreamEvent.Failed failed:
                        failure = failed.Message;
                        break;

                    case SpeechStreamEvent.Closed:
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SpeechStreamStartException ex)
        {
            await FallbackOrThrowAsync($"供应商会话启动失败：{ex.Message}", ct).ConfigureAwait(false);
            return await TranscribeWithFallbackAsync(samples, biasContext, ct).ConfigureAwait(false);
        }

        // 没有 Final 但有 Partial：按段号拼成终稿，保证不把已识别文本丢掉。
        if (finals.Count == 0 && partials.Count > 0)
        {
            finals.AddRange(partials.Values);
        }

        var text = string.Concat(finals).Trim();

        if (text.Length == 0)
        {
            // 供应商真的报了失败（会话断开、鉴权、超时）才算引擎故障；
            // 什么都没回但也没报错，说明这段它没听到字，与本地引擎的空结果同类。
            if (failure is { Length: > 0 })
            {
                throw new AsrInferenceException(failure);
            }

            throw new AsrEmptyResultException(samples.Length / 16000d);
        }

        return new TranscriptionResult
        {
            Text = text,
            Confidence = null,
            ElapsedMs = stopwatch.Elapsed.TotalMilliseconds,
        };
    }

    public async Task UnloadAsync(CancellationToken ct)
    {
        if (_disposed != 0)
        {
            return;
        }

        try
        {
            await _stream.StopAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or SpeechStreamStartException)
        {
            _logger.LogDebug(ex, "停止供应商子进程时出现可忽略的错误");
        }

        if (_fallback is not null)
        {
            await _fallback.UnloadAsync(ct).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stream.DisposeAsync().ConfigureAwait(false);

        if (_fallback is not null)
        {
            await _fallback.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<TranscriptionResult> TranscribeWithFallbackAsync(
        ReadOnlyMemory<float> samples,
        string biasContext,
        CancellationToken ct)
    {
        if (_fallback is null)
        {
            throw new AsrInferenceException(_fallbackReason ?? "供应商不可用，且没有可用的进程内引擎。");
        }

        if (_fallback.State != EngineState.Ready)
        {
            await _fallback.WarmupAsync(ct).ConfigureAwait(false);
        }

        return await _fallback.TranscribeAsync(samples, biasContext, ct).ConfigureAwait(false);
    }

    private async Task FallbackOrThrowAsync(string reason, CancellationToken ct)
    {
        if (_fallback is null)
        {
            throw new AsrLoadException(reason);
        }

        _logger.LogWarning("转写回落到进程内推理：{Reason}；{Delay:0} 秒后重试供应商", reason, _retryDelay.TotalSeconds);
        _usingFallback = true;
        _fallbackReason = reason;

        // 退避：供应商刚挂时不反复拉起子进程；后面逐次翻倍、封顶 60 秒，
        // 这样供应商恢复后最多一分钟内自动重新用上，不需要用户重启。
        _retryAt = _time.GetUtcNow() + _retryDelay;
        _retryDelay = TimeSpan.FromTicks(Math.Min(_retryDelay.Ticks * 2, MaxRetryDelay.Ticks));

        try
        {
            await _fallback.WarmupAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed != 0, this);

    private static EngineState MapStreamState(ProcessState state) => state switch
    {
        ProcessState.Warming or ProcessState.Restarting => EngineState.Loading,
        ProcessState.Ready => EngineState.Ready,
        ProcessState.Unavailable or ProcessState.Failed => EngineState.Faulted,
        _ => EngineState.Unloaded,
    };

    /// <summary>偏置文本按行拆成热词候选；剔除空行与重复项。</summary>
    private static IReadOnlyList<string>? SplitHotwords(string? biasContext)
    {
        if (string.IsNullOrWhiteSpace(biasContext))
        {
            return null;
        }

        var words = biasContext
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return words.Length == 0 ? null : words;
    }

    /// <summary>
    /// float32 -1..1 → 16 kHz / mono / s16le，固定 1280 字节一帧（40 ms）。
    /// 末帧不足补零到整帧，保证子进程按固定帧长解析。
    /// </summary>
    internal static async IAsyncEnumerable<ReadOnlyMemory<byte>> ToPcm16Chunks(
        ReadOnlyMemory<float> samples,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        if (samples.Length == 0)
        {
            yield break;
        }

        var index = 0;

        while (index < samples.Length)
        {
            ct.ThrowIfCancellationRequested();

            var take = Math.Min(samples.Length - index, SamplesPerChunk);
            var chunk = new byte[SpeechFrameType.AudioChunkBytes];
            WriteChunk(samples.Span.Slice(index, take), chunk);

            index += take;
            yield return chunk;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static void WriteChunk(ReadOnlySpan<float> source, byte[] destination)
    {
        var target = MemoryMarshal.Cast<byte, short>(destination.AsSpan());
        target.Clear();

        for (var i = 0; i < source.Length; i++)
        {
            var value = Math.Clamp(source[i], -1f, 1f);
            target[i] = (short)(value * short.MaxValue);
        }
    }
}
