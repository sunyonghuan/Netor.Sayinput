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
public sealed partial class ProviderAsrEngine : IAsrEngine
{
    private const int SamplesPerChunk = SpeechFrameType.AudioChunkBytes / sizeof(short);

    private readonly IProviderRegistry _registry;
    private readonly ISpeechStreamClient _stream;
    private readonly IAsrEngine? _fallback;
    private readonly ITranscriptionPreviewSink? _preview;
    private readonly AsrOptions? _asr;
    private readonly ILogger<ProviderAsrEngine> _logger;
    private readonly TimeProvider _time;

    /// <summary>声明了流式却一条 <c>Partial</c> 都没给的供应商，本进程内不再尝试预览（04 §4.2.2）。</summary>
    private readonly HashSet<string> _previewUnavailable = new(StringComparer.Ordinal);
    private readonly object _previewGate = new();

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
        TimeProvider? time = null,
        ITranscriptionPreviewSink? preview = null,
        AsrOptions? asr = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(logger);
        _registry = registry;
        _stream = stream;
        _logger = logger;
        _fallback = fallback;
        _time = time ?? TimeProvider.System;
        _preview = preview;
        _asr = asr;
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
        var provider = _registry.Active(ProviderSlot.Asr);
        var options = new SpeechSessionOptions
        {
            // 语言取用户配置：写死 zh 会让设置里的语言选择变成假开关（语音识别/策划/02 §5.3）。
            Language = SpeechSessionOptions.NormalizeLanguage(_asr?.Language),
            Hotwords = SplitHotwords(biasContext),
        };
        // 预览是否开启只看 manifest 声明，不按 providerId 分支（硬约束 3、FR-ASR-13）。
        var preview = ResolvePreview(provider);

        // 本段是否已经推过草稿。Final 只在「推过」时才补一帧，否则 partial=none 的供应商
        // 会因为 Final 也 Publish 而拿到一次预览，AC-6 的「与 L0 完全一致」就不成立。
        var previewed = false;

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
                        previewed = true;
                        PublishDraft(preview, finals, partial.SegmentId, partial.Text);
                        break;

                    case SpeechStreamEvent.Final final:
                        finals.Add(final.Text);
                        partials.Remove(final.SegmentId);
                        // 终稿到齐后草稿清空、文字转成前缀，但**不** Complete：
                        // 要等上层把文字落进缓冲再收尾，否则会闪一帧空白（04 §4.2.2）。
                        if (previewed)
                        {
                            PublishDraft(preview, finals, final.SegmentId, string.Empty);
                        }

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

        // 声明了流式却全段一条 Partial 都没给：视为声明不实，记一次并停用该供应商的预览（04 §4.2.2）。
        if (preview is not null && !previewed && finals.Count > 0 && provider is not null)
        {
            MarkPreviewUnavailable(provider.Id);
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
}
